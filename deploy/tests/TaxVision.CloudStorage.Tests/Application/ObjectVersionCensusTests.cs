using TaxVision.CloudStorage.Application.Storage;

namespace TaxVision.CloudStorage.Tests.Application;

// D-51 (F2-01): conteo por oficina de lo que la regla de 30 días borraría. Solo cuenta; nunca borra.
public sealed class ObjectVersionCensusTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid OfficeA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OfficeB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Counts_per_office_the_versions_replaced_more_than_30_days_ago()
    {
        var census = new ObjectVersionCensus(Now);

        census.AddKey(
            $"tenants/{OfficeA:N}/docs/a.pdf",
            [
                Version(latest: true, size: 10, daysAgo: 1),
                Version(latest: false, size: 20, daysAgo: 45), // reemplazada hace 1 día: todavía no
                Version(latest: false, size: 30, daysAgo: 90), // reemplazada hace 45 días: sí
            ]
        );
        census.AddKey($"tenants/{OfficeB:N}/docs/b.pdf", [Version(latest: true, size: 5, daysAgo: 400)]);

        var a = census.Offices.Single(o => o.TenantId == OfficeA);
        Assert.Equal(1, a.OldVersions);
        Assert.Equal(30, a.OldVersionBytes);
        Assert.Equal(0, a.DeletedObjectVersions);
        Assert.DoesNotContain(census.Offices, o => o.TenantId == OfficeB);
    }

    [Fact]
    public void A_deleted_file_still_in_minio_is_counted_apart()
    {
        var census = new ObjectVersionCensus(Now);

        // Sin versión actual: el archivo se borró y sus versiones siguen guardadas.
        census.AddKey(
            $"tenants/{OfficeA:N}/docs/gone.pdf",
            [Version(latest: false, size: 7, daysAgo: 3), Version(latest: false, size: 8, daysAgo: 60)]
        );
        census.AddKey("platform/receipts/r.pdf", [Version(latest: false, size: 4, daysAgo: 60)]);

        var a = census.Offices.Single(o => o.TenantId == OfficeA);
        Assert.Equal(2, a.DeletedObjectVersions);
        Assert.Equal(15, a.DeletedObjectBytes);
        Assert.Equal(0, a.OldVersions);
        Assert.Equal(1, census.Offices.Single(o => o.TenantId is null).DeletedObjectVersions);
    }

    private static StoredObjectVersion Version(bool latest, long size, int daysAgo) =>
        new(latest, size, Now.AddDays(-daysAgo));
}
