using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>Correos del pedido de exportación: a los operadores y a quien lo pidió, en inglés y en español.</summary>
public sealed class OfficeExportRequestTemplatesTests
{
    private const string RequestedKey = "platform.office_export_requested.v1";
    private const string DecidedKey = "auth.office_export_decided.v1";
    private static readonly FluidParser Parser = new();

    [Theory]
    [InlineData(RequestedKey)]
    [InlineData(DecidedKey)]
    public void Both_are_system_emails(string eventKey)
    {
        var seed = Seed(eventKey);

        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.Equal(SenderPolicy.SystemOnly, NotificationTemplateSeedSource.DeclaredSenderPolicy(seed.TemplateKey));
    }

    [Theory]
    [InlineData("En", false, "Data export request from Acme Tax (EX-1042)", "Blocked for billing")]
    [InlineData(
        "En",
        true,
        "Still waiting: data export request from Acme Tax (EX-1042)",
        "still waiting for an answer"
    )]
    [InlineData("Es", false, "Pedido de exportación de Acme Tax (EX-1042)", "Bloqueada por pago")]
    [InlineData("Es", true, "Sin respuesta: pedido de exportación de Acme Tax (EX-1042)", "sigue sin respuesta")]
    public void Operators_see_the_office_and_the_request(string language, bool reminder, string subject, string body)
    {
        var rendered = Render(
            RequestedKey,
            language,
            ("office_name", "Acme Tax"),
            ("ticket_number", "EX-1042"),
            ("is_closed", false),
            ("is_reminder", reminder),
            ("requested_by", "Ana Ruiz"),
            ("requested_at", "Dec 14, 2026"),
            ("console_url", "https://console.example/offices/1")
        );

        Assert.Equal(subject, rendered.Subject);
        Assert.Contains(body, rendered.Html);
        Assert.Contains("Ana Ruiz", rendered.Html);
        Assert.Contains("href=\"https://console.example/offices/1\"", rendered.Html);
    }

    [Theory]
    [InlineData("En", "Your data is ready to download (EX-1042)", "Sign in to download it until Dec 21, 2026")]
    [InlineData("Es", "Tus datos están listos para descargar (EX-1042)", "Inicia sesión para descargarla hasta el")]
    public void A_release_says_until_when(string language, string subject, string body)
    {
        var (renderedSubject, html) = RenderDecision(language, true, null);

        Assert.Equal(subject, renderedSubject);
        Assert.Contains(body, html);
        Assert.DoesNotContain("Reason:", html);
        Assert.DoesNotContain("Motivo:", html);
    }

    [Theory]
    [InlineData("En", "IdentityNotConfirmed", "confirm the identity")]
    [InlineData("En", "SuspectedFraud", "possible fraud")]
    [InlineData("En", "LegalOrder", "a legal order prevents")]
    [InlineData("Es", "IdentityNotConfirmed", "confirmar la identidad")]
    [InlineData("Es", "SuspectedFraud", "posible fraude")]
    [InlineData("Es", "LegalOrder", "una orden legal")]
    public void A_decline_says_why_and_that_it_can_be_requested_again(string language, string reason, string body)
    {
        var (_, html) = RenderDecision(language, false, reason);

        Assert.Contains(body, html);
        Assert.Contains(language == "En" ? "You can send a new request" : "Puedes enviar un pedido nuevo", html);
        Assert.DoesNotContain(language == "En" ? "Available until" : "Disponible hasta", html);
    }

    private static (string Subject, string Html) RenderDecision(string language, bool released, string? reason) =>
        Render(
            DecidedKey,
            language,
            ("first_name", "Ana"),
            ("office_name", "Acme Tax"),
            ("ticket_number", "EX-1042"),
            ("released", released),
            ("available_until", released ? "Dec 21, 2026" : null),
            ("decline_reason", reason),
            ("office_url", "https://acme.example")
        );

    private static (string Subject, string Html) Render(
        string eventKey,
        string language,
        params (string Name, object? Value)[] variables
    )
    {
        var seed = Seed(eventKey);
        var context = new TemplateContext();
        foreach (var (name, value) in variables)
            context.SetValue(name, value);
        context.SetValue("product_name", "TaxOffix");
        context.SetValue("language", language);
        return (
            Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
            Parser.Parse(seed.Html).Render(context, NullEncoder.Default)
        );
    }

    private static NotificationTemplateSeed Seed(string eventKey) =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == eventKey);
}
