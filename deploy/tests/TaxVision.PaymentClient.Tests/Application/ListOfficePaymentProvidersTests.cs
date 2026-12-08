using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Domain.TenantPaymentConfigs;
using TaxVision.PaymentClient.Domain.Tenants;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Application;

/// <summary>La consola ve qué proveedor conectó cada oficina y las que no tienen ninguno, sin claves.</summary>
public sealed class ListOfficePaymentProvidersTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Lists_every_office_with_its_setup_and_leaves_the_platform_out()
    {
        await using var db = InMemoryPaymentClient.CreateDb();
        var ready = Office(db, "Alpha Tax");
        var half = Office(db, "Beta Tax");
        Office(db, "Gamma Tax");
        Office(db, "TaxOffix", TenantKind.Platform);
        Config(db, ready, PaymentProviderCode.Stripe, "pk_live_1", active: true);
        Config(db, half, PaymentProviderCode.PayPal, "client-id", active: false);
        await db.SaveChangesAsync();

        var result = (await List(db)).Value;

        Assert.Equal(3, result.TotalCount);
        Assert.Equal(
            [("Alpha Tax", "Ready"), ("Beta Tax", "Incomplete"), ("Gamma Tax", "None")],
            result.Items.Select(office => (office.Name, office.Setup))
        );
    }

    [Theory]
    [InlineData(OfficePaymentSetup.Ready, "Alpha Tax")]
    [InlineData(OfficePaymentSetup.Incomplete, "Beta Tax")]
    [InlineData(OfficePaymentSetup.None, "Gamma Tax")]
    public async Task Filters_by_setup(OfficePaymentSetup setup, string expected)
    {
        await using var db = InMemoryPaymentClient.CreateDb();
        Config(db, Office(db, "Alpha Tax"), PaymentProviderCode.Stripe, "pk_live_1", active: true);
        Config(db, Office(db, "Beta Tax"), PaymentProviderCode.Stripe, "pk_live_2", active: false);
        Office(db, "Gamma Tax");
        await db.SaveChangesAsync();

        var result = (await List(db, setup: setup)).Value;

        Assert.Equal(expected, Assert.Single(result.Items).Name);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public async Task One_office_shows_its_providers_without_any_key()
    {
        await using var db = InMemoryPaymentClient.CreateDb();
        var office = Office(db, "Alpha Tax");
        Office(db, "Beta Tax");
        Config(db, office, PaymentProviderCode.PayPal, "client-id", active: false, "https://api-m.sandbox.paypal.com");
        Config(db, office, PaymentProviderCode.Stripe, "pk_test_abc", active: true);
        await db.SaveChangesAsync();

        var row = Assert.Single((await List(db, office)).Value.Items);

        Assert.Equal(["Stripe", "PayPal"], row.Providers.Select(provider => provider.ProviderCode));
        Assert.All(row.Providers, provider => Assert.True(provider.TestMode));
        var stripe = row.Providers[0];
        Assert.True(stripe is { IsActive: true, HasSecretKey: true, HasWebhookSecret: false, WebhookSetup: null });
        Assert.Equal("ACME TAX SVC", stripe.StatementDescriptor);
        Assert.Equal(Now, stripe.FirstActivatedAtUtc);
        Assert.False(row.Providers[1].HasSecretKey);
        Assert.DoesNotContain(
            typeof(OfficePaymentProviderResponse).GetProperties(),
            property => property.PropertyType == typeof(string) && property.Name.Contains("Key")
        );
    }

    private static Task<Result<PagedResult<OfficePaymentProvidersResponse>>> List(
        PaymentClientDbContext db,
        Guid? tenantId = null,
        OfficePaymentSetup? setup = null
    ) =>
        ListOfficePaymentProvidersHandler.Handle(
            new ListOfficePaymentProvidersQuery(tenantId, setup, 1, 50),
            new OfficePaymentProvidersReader(db),
            CancellationToken.None
        );

    private static Guid Office(PaymentClientDbContext db, string name, TenantKind kind = TenantKind.Customer)
    {
        var id = Guid.NewGuid();
        db.Tenants.Add(Tenant.Register(id, name, $"t{id:N}"[..12], kind, "America/New_York", Now).Value);
        return id;
    }

    private static void Config(
        PaymentClientDbContext db,
        Guid tenantId,
        PaymentProviderCode provider,
        string publishableKey,
        bool active,
        string? apiBaseUrl = null
    )
    {
        var config = TenantPaymentConfig
            .Create(
                tenantId,
                provider,
                TenantPaymentMode.DirectApiKeys,
                publishableKey,
                StatementDescriptor.Create("ACME TAX SVC").Value,
                Now,
                apiBaseUrl
            )
            .Value;
        if (active)
        {
            config.UpdateSecrets(EncryptedSecret.Create("cipher").Value, null, Guid.NewGuid(), Now);
            Assert.True(config.MarkActive(Guid.NewGuid(), Now).IsSuccess);
        }
        db.TenantPaymentConfigs.Add(config);
    }
}
