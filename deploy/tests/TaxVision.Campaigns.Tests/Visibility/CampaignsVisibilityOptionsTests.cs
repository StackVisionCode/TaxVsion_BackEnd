using TaxVision.Campaigns.Application.Runs.Audience;
using Xunit;

namespace TaxVision.Campaigns.Tests.Visibility;

// F0-01 (SP-01): sin configuración, cada empleado ve solo los clientes que tiene asignados.
public sealed class CampaignsVisibilityOptionsTests
{
    [Fact]
    public void Assignment_filter_is_on_without_configuration()
    {
        Assert.True(new CampaignsVisibilityOptions().Enabled);
    }
}
