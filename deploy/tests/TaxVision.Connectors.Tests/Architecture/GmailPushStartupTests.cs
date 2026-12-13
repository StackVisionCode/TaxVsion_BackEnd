using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace TaxVision.Connectors.Tests.Architecture;

/// <summary>CON-12 en el <c>Program.cs</c> real: sin audiencia configurada arranca, porque la de la app vive en la base.</summary>
public sealed class GmailPushStartupTests
{
    [Fact]
    public void MissingAudience_OutsideDevelopment_HostStarts()
    {
        using var factory = new ConnectorsRoutingHostFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Connectors:Webhooks:GmailPush:ExpectedAudience", "")
        );

        // El webhook sigue cerrado sin audiencia: lo cubre GmailPushWebhookControllerTests.
        Assert.NotNull(factory.Services);
    }
}
