using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// Correo de «firma completada»: muestra el ID de la solicitud y la página /verify de la oficina para comprobar un
/// PDF sellado; sin esos datos (eventos anteriores) no aparece nada.
/// </summary>
public sealed class SignatureCompletedTemplateTests
{
    private static readonly FluidParser Parser = new();

    private static NotificationTemplateSeed Seed =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == "sig.request_completed.v1");

    [Fact]
    public void It_declares_the_verification_variables_as_optional()
    {
        Assert.Contains(Seed.Variables, variable => variable is { Name: "verify_url", Type: VariableType.Url });
        Assert.Contains(
            Seed.Variables,
            variable => variable is { Name: "request_reference", Type: VariableType.String }
        );
    }

    [Theory]
    [InlineData("En", "Request ID:", "To confirm that a signed PDF has not been changed")]
    [InlineData("Es", "ID de la solicitud:", "Para confirmar que un PDF firmado no se modificó")]
    public void It_shows_the_request_id_and_the_office_verification_page(string language, string idLabel, string hint)
    {
        var html = Render(language, "https://manfer.taxoffix.io/verify", "SR-7K3M-9QXA");

        Assert.Contains(idLabel, html);
        Assert.Contains("SR-7K3M-9QXA", html);
        Assert.Contains(hint, html);
        Assert.Contains("href=\"https://manfer.taxoffix.io/verify\"", html);
    }

    [Fact]
    public void Without_the_new_data_nothing_about_verification_is_shown()
    {
        var html = Render("En", null, null);

        Assert.DoesNotContain("Request ID", html);
        Assert.DoesNotContain("/verify", html);
    }

    private static string Render(string language, string? verifyUrl, string? reference)
    {
        var context = new TemplateContext();
        context.SetValue("full_name", "Ana Perez");
        context.SetValue("completed_at", "Nov 30, 2026");
        context.SetValue("document_count", 1);
        context.SetValue("language", language);
        if (verifyUrl is not null)
            context.SetValue("verify_url", verifyUrl);
        if (reference is not null)
            context.SetValue("request_reference", reference);
        return Parser.Parse(Seed.Html).Render(context, NullEncoder.Default);
    }
}
