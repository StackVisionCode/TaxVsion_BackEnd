using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Infrastructure.Storage;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>Cada transición deja una fila de auditoría con fecha, motivo y actor; el historial sobrevive a la fila.</summary>
public sealed class CloudConnectionAuditTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Start = new(2030, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Connect_suspend_reactivate_suspend_and_revoke_leave_the_whole_trail()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var user = Guid.NewGuid();
        await new CloudConnectionCompletion(db).SaveAsync(
            CloudProviderOAuthState.Create(Tenant, user, CloudProviderIds.Dropbox, null),
            CloudProviderIds.Dropbox,
            "office@firm.com",
            "protected",
            CancellationToken.None
        );
        var repository = new TenantCloudConnectionRepository(db);
        var lifecycle = new CloudConnectionLifecycle(repository, new FakeTokenRevoker());

        await lifecycle.SuspendAsync(Tenant, CloudConnectionStateReason.EntitlementLost, Start, CancellationToken.None);
        await lifecycle.ReactivateAsync(Tenant, Start.AddDays(3), CancellationToken.None);
        await lifecycle.SuspendAsync(
            Tenant,
            CloudConnectionStateReason.SubscriptionSuspended,
            Start.AddDays(4),
            CancellationToken.None
        );
        await lifecycle.SweepGraceAsync(Tenant, Start.AddDays(34), CancellationToken.None);
        await db.SaveChangesAsync();

        var trail = await db
            .CloudConnectionAuditEntries.IgnoreQueryFilters()
            .OrderBy(entry => entry.OccurredAtUtc)
            .ToListAsync();
        Assert.Equal(
            [
                CloudConnectionStateReason.Connected,
                CloudConnectionStateReason.EntitlementLost,
                CloudConnectionStateReason.EntitlementRestored,
                CloudConnectionStateReason.SubscriptionSuspended,
                CloudConnectionStateReason.GraceExpired,
            ],
            trail.Select(entry => entry.Reason)
        );
        Assert.Equal(user.ToString(), trail[0].Actor);
        Assert.All(trail.Skip(1), entry => Assert.Equal("system", entry.Actor));
        Assert.All(trail, entry => Assert.Equal(Tenant, entry.TenantId));
    }

    [Fact]
    public async Task Reconnecting_moves_a_copy_policy_left_on_a_provider_without_a_connection()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var policy = TenantStoragePolicy.Create(Tenant, CloudProviderIds.GoogleDrive);
        policy.Configure(CloudProviderIds.GoogleDrive, "backup", "weekly", "22:00", "America/Chicago");
        db.StoragePolicies.Add(policy);
        await db.SaveChangesAsync();

        await new CloudConnectionCompletion(db).SaveAsync(
            CloudProviderOAuthState.Create(Tenant, Guid.NewGuid(), CloudProviderIds.OneDrive, null),
            CloudProviderIds.OneDrive,
            "office@firm.com",
            "protected",
            CancellationToken.None
        );

        Assert.Equal(CloudProviderIds.OneDrive, policy.ProviderId);
        Assert.Equal("backup", policy.Mode);
        Assert.Equal("22:00", policy.BackupTime);
    }
}
