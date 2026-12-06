using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Infrastructure.Persistence;
using DomainTenant = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Integration;

/// <summary>V2-F5-L01 contra SQL real: el historial se inserta sin cargar la colección y se lee en orden.</summary>
public sealed class TenantStatusHistoryIntegrationTests : IAsyncLifetime
{
    private readonly TenantTemporaryDatabase _database = new();
    private Guid _tenantId;

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        var tenant = DomainTenant.Create("Acme", "acme-history", "Etc/UTC", DateTime.UtcNow).Value;
        _tenantId = tenant.Id;
        await using var db = _database.NewContext();
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _database.DropAsync();

    [Fact]
    public async Task Status_changes_are_saved_and_read_newest_first()
    {
        var operatorId = Guid.NewGuid();
        await ChangeAsync(EnumTenantStatus.TenantStatus.Suspended, "Payment dispute opened by the bank.", operatorId);
        await ChangeAsync(EnumTenantStatus.TenantStatus.Active, "Payment dispute resolved in our favor.", operatorId);

        await using var read = _database.NewContext();
        var history = await new PlatformTenantReader(read).GetStatusHistoryAsync(_tenantId, 10);

        Assert.NotNull(history);
        Assert.Collection(
            history,
            newest => Assert.Equal(("Suspended", "Active"), (newest.FromStatus, newest.ToStatus)),
            oldest => Assert.Equal(("Active", "Suspended"), (oldest.FromStatus, oldest.ToStatus))
        );
        Assert.All(history, change => Assert.Equal(operatorId, change.ChangedByUserId));
        Assert.Equal("dispute", history[0].ReasonCode);
    }

    private async Task ChangeAsync(EnumTenantStatus.TenantStatus status, string reason, Guid operatorId)
    {
        await using var db = _database.NewContext();
        var tenant = await db.Tenants.SingleAsync(t => t.Id == _tenantId);
        var result = tenant.ChangeStatus(
            status,
            reason,
            "TCK-9",
            operatorId,
            tenant.Version,
            DateTime.UtcNow,
            "dispute"
        );
        Assert.True(result.IsSuccess);
        await db.SaveChangesAsync();
    }
}
