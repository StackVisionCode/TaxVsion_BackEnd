using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates;

public sealed class TemplateKeyPolicyTests
{
    private static readonly TemplateKeyPolicy Policy = NotificationTemplateSeedSource.CreateKeyPolicy();

    [Fact]
    public void Every_seeded_key_has_an_entry()
    {
        foreach (var seed in NotificationTemplateSeedSource.All)
            Assert.True(Policy.IsKnown(Key(seed.TemplateKey)), seed.TemplateKey);
    }

    [Fact]
    public void Unknown_key_is_not_overridable()
    {
        var unknown = Key("office.custom.unknown");

        Assert.False(Policy.IsKnown(unknown));
        Assert.False(Policy.CanTenantOverride(unknown));
        Assert.Empty(Policy.SystemVariables(unknown));
    }

    [Fact]
    public void No_key_is_overridable_yet()
    {
        foreach (var seed in NotificationTemplateSeedSource.All)
            Assert.False(Policy.CanTenantOverride(Key(seed.TemplateKey)), seed.TemplateKey);
    }

    [Fact]
    public void System_variables_come_from_the_seeded_definition()
    {
        var variables = Policy.SystemVariables(Key("auth.password_reset"));

        Assert.Contains("preheader", variables);
        Assert.DoesNotContain("not_a_variable", variables);
    }

    private static TemplateKey Key(string value) => TemplateKey.Create(value).Value;
}
