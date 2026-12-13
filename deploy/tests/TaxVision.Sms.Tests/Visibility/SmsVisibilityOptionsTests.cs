using TaxVision.Sms.Application.Abstractions;
using Xunit;

namespace TaxVision.Sms.Tests.Visibility;

// F0-01 (SP-01): sin configuración, cada empleado ve solo los clientes que tiene asignados.
public sealed class SmsVisibilityOptionsTests
{
    [Fact]
    public void Assignment_filter_is_on_without_configuration()
    {
        Assert.True(new SmsVisibilityOptions().Enabled);
    }
}
