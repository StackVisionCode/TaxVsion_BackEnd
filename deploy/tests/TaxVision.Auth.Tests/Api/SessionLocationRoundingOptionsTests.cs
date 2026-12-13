using TaxVision.Auth.Api.Bootstrap;

namespace TaxVision.Auth.Tests.Api;

/// <summary>D-113 (PB-16): el job que redondea la ubicación de las sesiones viejas empieza en simulación.</summary>
public sealed class SessionLocationRoundingOptionsTests
{
    [Fact]
    public void The_job_starts_in_simulation()
    {
        var options = new SessionLocationRoundingOptions();

        Assert.Equal(
            ("Auth:SessionLocationRounding", true, true),
            (SessionLocationRoundingOptions.SectionName, options.Enabled, options.DryRun)
        );
    }
}
