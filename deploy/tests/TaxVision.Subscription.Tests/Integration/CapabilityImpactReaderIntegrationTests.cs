using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>Vista previa de la pausa contra SQL Server: OPENJSON cuenta solo las oficinas con la clave en "True".</summary>
public sealed class CapabilityImpactReaderIntegrationTests : IAsyncLifetime
{
    // Clave propia de la prueba: el conteo no depende de los datos locales.
    private readonly string _key = $"test.pause_{Guid.NewGuid():N}"[..40];
    private readonly SubscriptionIntegrationDb _on = new();
    private readonly SubscriptionIntegrationDb _off = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _on.CleanupAsync();
        await _off.CleanupAsync();
    }

    [Fact]
    public async Task Counts_only_the_offices_with_the_key_on()
    {
        await SeedSnapshotAsync(_on, "True");
        await SeedSnapshotAsync(_off, "False");

        await using var read = _on.NewContext();
        var reader = new CapabilityImpactReader(read);

        Assert.Equal(1, await reader.CountOfficesWithKeyOnAsync(_key));
        Assert.Equal(0, await reader.CountOfficesWithKeyOnAsync(_key + "_missing"));
    }

    private async Task SeedSnapshotAsync(SubscriptionIntegrationDb db, string value)
    {
        var subscription = await db.SeedActiveSubscriptionAsync();
        await using var seed = db.NewContext();
        seed.EntitlementSnapshots.Add(
            TenantEntitlementSnapshot
                .Rebuild(
                    db.TenantId,
                    0,
                    subscription.PlanCode,
                    subscription.PlanVersionId,
                    "Active",
                    1,
                    1,
                    [
                        new EntitlementEntry(
                            EntitlementKey.Create(_key).Value,
                            EntitlementValueType.Bool,
                            value,
                            EntitlementStatus.Active,
                            EntitlementSource.Plan,
                            null
                        ),
                    ],
                    DateTime.UtcNow
                )
                .Value
        );
        await seed.SaveChangesAsync();
    }
}
