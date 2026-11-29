using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>El informe del run muestra a quién fue cada unidad (en Push, el nombre del cliente).</summary>
public sealed class CampaignRunResponseTests
{
    [Fact]
    public void Each_unit_carries_the_recipient_name()
    {
        var run = CampaignRun
            .Start(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Manual",
                [new RunRecipientDraft(Guid.NewGuid().ToString("N"), CampaignChannel.Push, null, null, "Ana Diaz")]
            )
            .Value;

        var response = CampaignRunResponse.From(run);

        Assert.Equal("Ana Diaz", Assert.Single(response.Recipients).Name);
    }
}
