using TaxVision.Billing.Application.Abstractions;
using Xunit;

namespace TaxVision.Billing.Tests.Visibility;

// F0-01 (SP-01): sin configuración, cada empleado ve solo los clientes que tiene asignados.
public sealed class BillingVisibilityOptionsTests
{
    [Fact]
    public void Assignment_filter_is_on_without_configuration()
    {
        Assert.True(new BillingVisibilityOptions().Enabled);
    }
}
