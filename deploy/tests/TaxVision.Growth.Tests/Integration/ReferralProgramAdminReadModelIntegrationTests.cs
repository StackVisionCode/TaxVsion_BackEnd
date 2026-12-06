using BuildingBlocks.Tenancy;
using TaxVision.Growth.Infrastructure.Persistence.Repositories.Referrals;
using TaxVision.Growth.Tests.Domain;
using TaxVision.Referrals.Domain.Programs;

namespace TaxVision.Growth.Tests.Integration;

/// <summary>
/// Contra SQL Server (base temporal): la plataforma lista sus programas de referidos del más nuevo al más viejo, con
/// los Draft incluidos y filtro por estado, y abre uno por id. Otro contexto no ve nada.
/// </summary>
public sealed class ReferralProgramAdminReadModelIntegrationTests : IAsyncLifetime
{
    private readonly GrowthTemporaryDatabase _database = new();

    public Task InitializeAsync() => _database.CreateAsync();

    public Task DisposeAsync() => _database.DropAsync();

    [Fact]
    public async Task Programs_are_listed_newest_first_with_drafts_and_open_by_id()
    {
        var oldest = await SeedAsync("T2T-OLD", activate: true, GrowthTestData.NowUtc.AddDays(-3));
        var middle = await SeedAsync("T2T-MID", activate: false, GrowthTestData.NowUtc.AddDays(-2));
        var newest = await SeedAsync("T2T-NEW", activate: false, GrowthTestData.NowUtc.AddDays(-1));

        await using var db = _database.NewContext(PlatformTenant.Id);
        var readModel = new ReferralAdminReadModel(db, new FixedTenant(PlatformTenant.Id));

        var all = await readModel.ListProgramsAsync(null, 1, 2);
        Assert.Equal(3, all.TotalCount);
        Assert.Equal([newest, middle], all.Items.Select(p => p.ProgramId));

        var drafts = await readModel.ListProgramsAsync(ReferralProgramStatus.Draft, 1, 20);
        Assert.Equal([newest, middle], drafts.Items.Select(p => p.ProgramId));
        Assert.All(drafts.Items, p => Assert.Equal(ReferralProgramStatus.Draft, p.Status));

        var one = await readModel.GetProgramAsync(oldest);
        Assert.Equal(ReferralProgramStatus.Active, one!.Status);
        Assert.Equal("T2T-OLD", one.ProgramCode);
        Assert.Null(await readModel.GetProgramAsync(Guid.NewGuid()));

        // Fuera del tenant de plataforma no se ve ningún programa.
        await using var office = _database.NewContext(GrowthTestData.ReferrerTenantId);
        var other = new ReferralAdminReadModel(office, new FixedTenant(GrowthTestData.ReferrerTenantId));
        Assert.Empty((await other.ListProgramsAsync(null, 1, 20)).Items);
        Assert.Null(await other.GetProgramAsync(oldest));
    }

    private async Task<Guid> SeedAsync(string code, bool activate, DateTime nowUtc)
    {
        var program = ReferralProgram
            .Create(
                code,
                $"Program {code}",
                ReferralProgramScope.Platform,
                tenantScopeId: null,
                ReferralFlowType.TenantToTenant,
                ReferralProgramPolicy.TenantToTenantDefaults(),
                nowUtc,
                null,
                $"key-{code}",
                GrowthTestData.Sha('1'),
                GrowthTestData.ActorId,
                nowUtc
            )
            .Value;
        if (activate)
            Assert.True(program.Activate(GrowthTestData.ActorId, nowUtc).IsSuccess);

        await using var db = _database.NewContext(PlatformTenant.Id);
        db.ReferralPrograms.Add(program);
        await db.SaveChangesAsync();
        return program.Id;
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
