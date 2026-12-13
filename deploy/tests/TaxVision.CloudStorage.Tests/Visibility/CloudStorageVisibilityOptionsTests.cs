using TaxVision.CloudStorage.Application.Abstractions;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Visibility;

// F0-01 (SP-01): sin configuración, cada empleado ve solo los clientes que tiene asignados.
public sealed class CloudStorageVisibilityOptionsTests
{
    [Fact]
    public void Assignment_filter_is_on_without_configuration()
    {
        Assert.True(new CloudStorageVisibilityOptions().Enabled);
    }
}
