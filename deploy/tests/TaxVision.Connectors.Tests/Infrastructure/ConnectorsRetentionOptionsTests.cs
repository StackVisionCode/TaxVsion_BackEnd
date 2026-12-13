using TaxVision.Connectors.Infrastructure.Jobs;

namespace TaxVision.Connectors.Tests.Infrastructure;

// F2-03 (CN-09, D-41): la auditoría de conexiones se borra a los 90 días; la retención viene encendida.
public sealed class ConnectorsRetentionOptionsTests
{
    [Fact]
    public void Retention_is_on_by_default_at_ninety_days()
    {
        var options = new ConnectorsRetentionOptions();

        Assert.True(options.Enabled);
        Assert.Equal(90, options.RetentionDays);
    }
}
