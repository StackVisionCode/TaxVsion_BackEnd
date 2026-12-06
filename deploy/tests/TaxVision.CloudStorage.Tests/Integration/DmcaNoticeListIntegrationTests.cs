using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// Listado DMCA de plataforma contra el SQL Server real: con el contexto del operador (otra oficina en el token) ve
/// solo los avisos de la oficina pedida, con la categoría calculada del archivo, paginado y filtrado por estado.
/// </summary>
public sealed class DmcaNoticeListIntegrationTests : IAsyncLifetime
{
    private readonly Guid _office = Guid.NewGuid();
    private readonly Guid _otherOffice = Guid.NewGuid();
    private readonly Guid _operatorTenant = Guid.NewGuid();
    private readonly DateTime _now = DateTime.UtcNow;

    public async Task InitializeAsync()
    {
        await Seed(_office, "photo.jpg", _now.AddMinutes(-2), reinstate: false);
        await Seed(_office, "return.pdf", _now.AddMinutes(-1), reinstate: true);
        await Seed(_otherOffice, "other.pdf", _now, reinstate: false);
    }

    public async Task DisposeAsync()
    {
        foreach (var tenant in new[] { _office, _otherOffice })
        {
            await using var db = NewContext(tenant);
            await db.DmcaNotices.IgnoreQueryFilters().Where(n => n.TenantId == tenant).ExecuteDeleteAsync();
            await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenant).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Lists_only_the_office_notices_with_category()
    {
        await using var db = NewContext(_operatorTenant);
        var reader = new DmcaNoticeListReader(db);

        var all = await reader.ListAsync(_office, null, 1, 10, CancellationToken.None);
        Assert.Equal(2, all.TotalCount);
        Assert.Equal([StorageCategories.Documents, StorageCategories.Images], all.Items.Select(i => i.Category));
        Assert.Equal(["Reinstated", "Received"], all.Items.Select(i => i.Status));
        Assert.NotNull(all.Items[0].ResolvedAtUtc);

        var received = await reader.ListAsync(_office, DmcaNoticeStatus.Received, 1, 10, CancellationToken.None);
        Assert.Equal(StorageCategories.Images, Assert.Single(received.Items).Category);

        var second = await reader.ListAsync(_office, null, 2, 1, CancellationToken.None);
        Assert.Equal(2, second.TotalCount);
        Assert.Equal("Received", Assert.Single(second.Items).Status);
    }

    private async Task Seed(Guid tenant, string name, DateTime registeredAt, bool reinstate)
    {
        var key = ObjectKey.Create($"tenants/{tenant:N}/tenant/documents/2025/{Guid.NewGuid():N}.bin").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                tenant,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2025,
                key,
                name,
                "application/octet-stream",
                10,
                Guid.NewGuid(),
                _now,
                _now.AddHours(24)
            )
            .Value;
        var notice = DmcaNotice
            .Register(
                Guid.NewGuid(),
                tenant,
                file.Id,
                "Acme Rights Holder",
                ClaimantEmail.Create("legal@acme.example").Value,
                "A work",
                "The same work",
                true,
                Guid.NewGuid(),
                registeredAt
            )
            .Value;
        if (reinstate)
            Assert.True(notice.Reinstate(Guid.NewGuid(), "Claim withdrawn by the holder", _now).IsSuccess);

        await using var db = NewContext(tenant);
        db.Files.Add(file);
        db.DmcaNotices.Add(notice);
        await db.SaveChangesAsync();
    }

    private static CloudStorageDbContext NewContext(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
