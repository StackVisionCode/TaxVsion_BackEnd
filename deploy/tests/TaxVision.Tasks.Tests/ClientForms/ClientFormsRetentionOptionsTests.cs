using TaxVision.Tasks.ClientForms.Application.Common;

namespace TaxVision.Tasks.Tests.ClientForms;

// CP-02 (D-11): la purga de formularios nace encendida y todas sus reglas en simulación.
public sealed class ClientFormsRetentionOptionsTests
{
    [Fact]
    public void Defaults_are_enabled_with_every_rule_in_dry_run()
    {
        var options = new ClientFormsRetentionOptions();

        Assert.True(options.Enabled);
        Assert.True(options.DryRun);
        Assert.True(options.SupersededSensitive.DryRun);
        Assert.True(options.CancelledWithoutSubmission.DryRun);
        Assert.True(options.ExternalUnlinked.DryRun);
        Assert.True(options.AccessTokens.DryRun);
    }
}
