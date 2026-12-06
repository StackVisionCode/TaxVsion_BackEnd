using Microsoft.EntityFrameworkCore;
using TaxVision.Wallet.Application.Platform;
using TaxVision.Wallet.Domain.Platform;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Infrastructure.Persistence.Repositories;
using TaxVision.Wallet.Tests.TestDoubles;
using WalletAggregate = TaxVision.Wallet.Domain.Wallet.Wallet;

namespace TaxVision.Wallet.Tests.Integration;

/// <summary>Contra SQL Server: el tope sembrado por la migración, el ajuste idempotente y el gasto global.</summary>
public sealed class PlatformWalletIntegrationTests
{
    private const string Reason = "Manual correction approved by finance";

    [Fact]
    public async Task Migration_seeds_the_500_usd_adjustment_cap()
    {
        await using var db = WalletTestDatabase.NewContext(Guid.NewGuid());

        var settings = await new WalletPlatformSettingsRepository(db).GetAsync();

        Assert.NotNull(settings);
        Assert.Equal(WalletPlatformSettings.DefaultMaxAdjustmentMicros, settings.MaxAdjustmentMicros);
    }

    [Fact]
    public async Task Adjustment_is_appended_once_per_idempotency_key()
    {
        var tenantId = Guid.NewGuid();
        var key = $"it-{Guid.NewGuid():N}";

        var first = await AdjustAsync(tenantId, 7_000_000, key);
        var replay = await AdjustAsync(tenantId, 7_000_000, key);

        Assert.True(first.IsSuccess);
        Assert.True(replay.Value.WasReplay);
        await using var db = WalletTestDatabase.NewContext(tenantId);
        var entry = Assert.Single(await db.LedgerEntries.Where(e => e.TenantId == tenantId).ToListAsync());
        Assert.Equal(MovementType.Adjustment, entry.Movement);
        Assert.Equal(PlatformWalletAdjustments.ReferenceType, entry.ReferenceType);
        Assert.Equal(7_000_000, (await db.Wallets.SingleAsync(w => w.TenantId == tenantId)).PostedMicros);
    }

    [Fact]
    public async Task Global_spend_adds_consumption_across_offices()
    {
        var tenantId = Guid.NewGuid();
        var before = DateTime.UtcNow.AddMinutes(-1);
        await using (var db = WalletTestDatabase.NewContext(tenantId))
        {
            var wallet = WalletAggregate.Create(tenantId).Value;
            db.Wallets.Add(wallet);
            db.LedgerEntries.Add(wallet.Credit(Usd(10_000_000), "topup:it").Value);
            db.LedgerEntries.Add(wallet.Reserve(Usd(3_000_000), "reserve:it").Value);
            db.LedgerEntries.Add(wallet.Consume(Usd(2_500_000), "consume:it").Value);
            await db.SaveChangesAsync();
        }

        await using var read = WalletTestDatabase.NewContext(Guid.NewGuid());
        var spend = await new PlatformWalletReader(read).GetSpendAsync(before, DateTime.UtcNow.AddMinutes(1), 1_000);

        var office = Assert.Single(spend.TopTenants, t => t.TenantId == tenantId);
        Assert.Equal(2_500_000, office.SpentMicros);
        Assert.True(spend.SpentMicros >= 2_500_000);
        Assert.True(spend.TopUpMicros >= 10_000_000);
        Assert.True(spend.WalletCount >= 1);
    }

    private static async Task<BuildingBlocks.Results.Result<PlatformWalletAdjustmentView>> AdjustAsync(
        Guid tenantId,
        long amountMicros,
        string key
    )
    {
        await using var db = WalletTestDatabase.NewContext(tenantId);
        return await AdjustWalletByOperatorHandler.Handle(
            new AdjustWalletByOperatorCommand(tenantId, Guid.NewGuid(), amountMicros, Reason, key),
            new WalletRepository(db),
            new WalletPlatformSettingsRepository(db),
            db,
            RecordingMessageBus.Create().Bus,
            CancellationToken.None
        );
    }
}
