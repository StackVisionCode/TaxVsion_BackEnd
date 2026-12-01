using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// SCR-PD (SCR-010): la evidencia de un envío guarda las variables NO sensibles. Todo enlace (puede llevar token) y
/// todo código de un solo uso es sensible y nunca queda guardado.
/// </summary>
public sealed class SensitiveVariableCatalogTests
{
    [Theory]
    [InlineData("reset_link", VariableType.Url)]
    [InlineData("invite_link", VariableType.Url)]
    [InlineData("join_link", VariableType.Url)]
    [InlineData("access_link", VariableType.Url)]
    [InlineData("payment_link", VariableType.Url)]
    [InlineData("action_url", VariableType.Url)]
    [InlineData("code", VariableType.String)]
    [InlineData("otp_code", VariableType.String)]
    [InlineData("meeting_code", VariableType.String)]
    public void Every_link_token_and_code_variable_is_marked_sensitive(string name, VariableType type)
    {
        Assert.True(TemplateVariableSensitivity.IsSensitive(name, type));
    }

    [Theory]
    [InlineData("invoice_number", VariableType.String)]
    [InlineData("client_name", VariableType.String)]
    [InlineData("error_code", VariableType.String)]
    [InlineData("due_date", VariableType.Date)]
    public void Plain_content_is_not_sensitive(string name, VariableType type)
    {
        Assert.False(TemplateVariableSensitivity.IsSensitive(name, type));
    }

    [Fact]
    public void Every_seeded_link_is_sensitive()
    {
        var links = NotificationTemplateSeedSource
            .All.SelectMany(NotificationTemplateSeedSource.VariablesWithPreheader)
            .Where(v => v.Type == VariableType.Url);

        Assert.All(links, v => Assert.True(TemplateVariableSensitivity.IsSensitive(v.Name, v.Type), v.Name));
    }
}
