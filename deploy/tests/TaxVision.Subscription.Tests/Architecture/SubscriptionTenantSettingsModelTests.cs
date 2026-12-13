using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Infrastructure.Persistence;
using Xunit;

namespace TaxVision.Subscription.Tests.Architecture;

/// <summary>Los ajustes por oficina solo guardan lo que alguna regla lee (D-110).</summary>
public sealed class SubscriptionTenantSettingsModelTests
{
    [Fact]
    public void Tenant_settings_table_has_only_the_columns_that_rules_read()
    {
        using var db = new SubscriptionDbContext(
            new DbContextOptionsBuilder<SubscriptionDbContext>().UseSqlServer("Server=unused;Database=unused").Options,
            new NoTenant()
        );

        var columns = db
            .Model.FindEntityType(typeof(SubscriptionTenantSettings))!
            .GetProperties()
            .Select(property => property.GetColumnName())
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "AllowAddons",
                "CreatedAtUtc",
                "CreatedBy",
                "Id",
                "MaxSeatsAllowed",
                "PauseSeatRenewalsWhenBaseSuspended",
                "TenantId",
                "UpdatedAtUtc",
                "UpdatedBy",
            },
            columns
        );
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
