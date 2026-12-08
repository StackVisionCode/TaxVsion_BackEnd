using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using BuildingBlocks.TimeZones;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;

namespace TaxVision.Mobile.Tests.TestDoubles;

/// <summary>Catálogo del IRS y base en memoria para las pruebas de kilometraje.</summary>
internal static class MileageRatesKit
{
    /// <summary>El catálogo sembrado; sin zona, UTC.</summary>
    public static StandardRateBook Book(TimeZoneInfo? zone = null) => new(Seeded(), zone ?? TimeZoneInfo.Utc);

    public static IReadOnlyList<StandardMileageRate> Seeded() =>
        IrsStandardMileageRates
            .All.Select(p =>
                StandardMileageRate.Seed(
                    p,
                    IrsStandardMileageRates.SourceFor(p.EffectiveFrom),
                    IrsStandardMileageRates.SourceUrl,
                    IrsStandardMileageRates.VerifiedAtUtc
                )
            )
            .ToArray();

    /// <summary>Base en memoria con el catálogo sembrado, sin oficina en el contexto.</summary>
    public static MobileDbContext Db()
    {
        var db = new MobileDbContext(
            new DbContextOptionsBuilder<MobileDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenant()
        );
        db.Database.EnsureCreated();
        return db;
    }

    public static StandardMileageRates Rates(MobileDbContext db, string iana = "UTC") => new(db, new Zones(iana));

    public sealed class Zones(string iana) : ITenantTimeZoneResolver
    {
        public Task<ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new ResolvedTimeZone(iana, TimeZoneInfo.FindSystemTimeZoneById(iana), false));

        public void Forget(Guid tenantId) { }
    }

    /// <summary>Regla de la plataforma con un mínimo fijo.</summary>
    public sealed class MinimumDays(int days) : IMileagePolicyRepository
    {
        public Task<MileagePolicy?> GetAsync(CancellationToken ct) => Task.FromResult<MileagePolicy?>(null);

        public Task<int> MinimumDaysAsync(CancellationToken ct) => Task.FromResult(days);

        public Task<IReadOnlyList<MileagePolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MileagePolicyChange>>([]);

        public void Add(MileagePolicy policy) => throw new NotSupportedException();
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
