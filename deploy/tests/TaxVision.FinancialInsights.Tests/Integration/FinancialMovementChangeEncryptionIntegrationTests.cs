using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Infrastructure.Persistence;
using TaxVision.FinancialInsights.Infrastructure.Security;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>IA-08: el historial de correcciones (valor anterior, nuevo y motivo) se guarda cifrado; lo viejo se cifra.</summary>
public sealed class FinancialMovementChangeEncryptionIntegrationTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly AesGcmSecretProtector _protector = new(RandomNumberGenerator.GetBytes(32));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        await db.FinancialMovementChanges.IgnoreQueryFilters().Where(c => c.TenantId == _tenant).ExecuteDeleteAsync();
        await db.FinancialMovements.IgnoreQueryFilters().Where(m => m.TenantId == _tenant).ExecuteDeleteAsync();
        await db.ImportDocuments.IgnoreQueryFilters().Where(d => d.TenantId == _tenant).ExecuteDeleteAsync();
        await db.ImportBatches.IgnoreQueryFilters().Where(b => b.TenantId == _tenant).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Corrections_are_stored_encrypted_and_read_back_in_clear()
    {
        Guid movementId;
        await using (var db = FinancialInsightsIntegrationDatabase.NewContext(_protector))
            movementId = await SeedCorrectedMovementAsync(db);

        var raw = await RawAsync(movementId);
        Assert.DoesNotContain("Coffee Shop", raw);
        Assert.DoesNotContain("Bank typo", raw);
        Assert.All(raw, value => Assert.True(_protector.TryUnprotect(value, out _, out _)));

        await using var read = FinancialInsightsIntegrationDatabase.NewContext(_protector);
        var change = await read
            .FinancialMovementChanges.IgnoreQueryFilters()
            .SingleAsync(c => c.MovementId == movementId && c.Field == MovementFields.Description);
        Assert.Equal(
            ("Coffee Shop", "Coffee Shop Downtown", "Bank typo"),
            (change.OldValue, change.NewValue, change.Reason)
        );
    }

    [Fact]
    public async Task Legacy_plain_corrections_are_encrypted_by_the_backfill()
    {
        Guid movementId;
        await using (var plain = FinancialInsightsIntegrationDatabase.NewContext())
            movementId = await SeedCorrectedMovementAsync(plain);
        Assert.Contains("Coffee Shop", await RawAsync(movementId));

        await using (var db = FinancialInsightsIntegrationDatabase.NewContext(_protector))
        {
            var store = new FinancialMovementChangeEncryptionStore(db);
            var rows = await db
                .FinancialMovementChanges.IgnoreQueryFilters()
                .CountAsync(c => c.MovementId == movementId);
            Assert.Equal(rows, await store.EncryptLegacyAsync(50, _tenant));
            // Una segunda pasada no encuentra nada que cifrar.
            Assert.Equal(0, await store.EncryptLegacyAsync(50, _tenant));
        }

        var raw = await RawAsync(movementId);
        Assert.DoesNotContain("Coffee Shop", raw);
        await using var read = FinancialInsightsIntegrationDatabase.NewContext(_protector);
        var change = await read
            .FinancialMovementChanges.IgnoreQueryFilters()
            .SingleAsync(c => c.MovementId == movementId && c.Field == MovementFields.Description);
        Assert.Equal(
            ("Coffee Shop", "Coffee Shop Downtown", "Bank typo"),
            (change.OldValue, change.NewValue, change.Reason)
        );
    }

    private async Task<Guid> SeedCorrectedMovementAsync(FinancialInsightsDbContext db)
    {
        var batch = ImportBatch.Create(_tenant, _customer, Guid.NewGuid(), [Guid.NewGuid()]).Value;
        db.ImportBatches.Add(batch);
        var movement = FinancialMovement
            .Create(
                _tenant,
                _customer,
                batch.Documents[0].Id,
                new DateOnly(2026, 3, 2),
                "Coffee Shop",
                12.5m,
                "USD",
                "debit",
                "Meals",
                1
            )
            .Value;
        db.FinancialMovements.Add(movement);
        await db.SaveChangesAsync();

        var corrected = movement.Correct(
            new MovementCorrection(Description: "Coffee Shop Downtown", Reason: "Bank typo"),
            movement.Version,
            Guid.NewGuid(),
            DateTime.UtcNow
        );
        Assert.True(corrected.IsSuccess);
        await db.SaveChangesAsync();
        return movement.Id;
    }

    // Lo que hay en la columna, sin pasar por el convertidor.
    private static async Task<string[]> RawAsync(Guid movementId)
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var values = await db
            .Database.SqlQuery<string>(
                $"SELECT OldValue AS Value FROM dbo.FinancialMovementChanges WHERE MovementId = {movementId} UNION ALL SELECT NewValue FROM dbo.FinancialMovementChanges WHERE MovementId = {movementId} UNION ALL SELECT Reason FROM dbo.FinancialMovementChanges WHERE MovementId = {movementId} AND Reason IS NOT NULL"
            )
            .ToListAsync();
        return values.ToArray();
    }
}
