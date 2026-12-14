using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// V2-F8: aviso DMCA a la oficina del archivo (id y categoría, sin nombre; cómo contranotificar) y alerta de operación a
/// los operadores (servicio, problema, conteo y antigüedad; nunca el cuerpo de un mensaje). Plantillas de sistema en
/// inglés y español que nadie sustituye.
/// </summary>
public sealed class DmcaNoticeAndOpsAlertTemplatesTests
{
    private static readonly FluidParser Parser = new();

    public static TheoryData<string> Keys => ["cloudstorage.dmca_notice_recorded.v1", "platform.ops_alert.v1"];

    private static NotificationTemplateSeed Seed(string eventKey) =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == eventKey);

    [Theory]
    [MemberData(nameof(Keys))]
    public void Each_is_a_branded_system_template_nobody_replaces(string eventKey)
    {
        var seed = Seed(eventKey);

        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.False(seed.Overridable);
        var key = TemplateKey.Create(seed.TemplateKey).Value;
        Assert.True(NotificationTemplateSeedSource.CreateKeyPolicy().IsKnown(key));
        Assert.False(NotificationTemplateSeedSource.CreateKeyPolicy().CanTenantOverride(key));
        Assert.Contains(seed.Variables, variable => variable.Name == "language");
    }

    [Theory]
    [InlineData("En", "A file in your office was removed after a DMCA notice", "Submit a counter-notice")]
    [InlineData("Es", "Se retiró un archivo de tu oficina por un aviso DMCA", "Presentar una contranotificación")]
    public void The_dmca_notice_names_the_file_by_id_and_explains_the_counter_notice(
        string language,
        string subject,
        string counterNotice
    )
    {
        var (renderedSubject, html) = Render(
            "cloudstorage.dmca_notice_recorded.v1",
            language,
            new()
            {
                ["recorded_at"] = "Dec 4, 2026",
                ["notice_reference"] = "notice-123",
                ["file_reference"] = "file-456",
                ["category"] = "Images",
            }
        );

        Assert.Equal(subject, renderedSubject);
        Assert.Contains("file-456", html);
        Assert.Contains("notice-123", html);
        Assert.Contains(counterNotice, html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("file_name", Seed("cloudstorage.dmca_notice_recorded.v1").Html);
    }

    [Theory]
    [InlineData("En", "outbox_stale", "System alert: tasks", "waiting to be sent")]
    [InlineData("Es", "outbox_stale", "Alerta del sistema: tasks", "esperan para salir")]
    [InlineData("En", "dead_letters", "System alert: tasks", "failed and are parked")]
    [InlineData("En", "job_failing", "System alert: tasks", "failed several times in a row")]
    [InlineData("Es", "job_failing", "Alerta del sistema: tasks", "falló varias veces seguidas")]
    public void The_ops_alert_explains_the_problem_in_the_reader_language(
        string language,
        string problem,
        string subject,
        string explanation
    )
    {
        var (renderedSubject, html) = Render(
            "platform.ops_alert.v1",
            language,
            new()
            {
                ["service"] = "tasks",
                ["issues"] = new List<Dictionary<string, object>> { Issue("tasks", problem) },
                ["detected_at"] = "Dec 4, 2026",
                ["console_url"] = "https://console.taxoffix.io",
            }
        );

        Assert.Equal(subject, renderedSubject);
        Assert.Contains(explanation, html);
        Assert.Contains("https://console.taxoffix.io", html);
    }

    [Theory]
    [InlineData("En", "once a day")]
    [InlineData("Es", "una vez al día")]
    public void The_ops_alert_lists_every_problem_in_one_email(string language, string frequency)
    {
        var (subject, html) = Render(
            "platform.ops_alert.v1",
            language,
            new()
            {
                ["service"] = "billing +1",
                ["issues"] = new List<Dictionary<string, object>>
                {
                    Issue("billing", "dead_letters"),
                    Issue("documents", "outbox_stale"),
                },
                ["detected_at"] = "Dec 4, 2026",
            }
        );

        Assert.EndsWith("billing +1", subject);
        Assert.Contains(">billing<", html);
        Assert.Contains(">documents<", html);
        Assert.Contains(frequency, html);
    }

    private static Dictionary<string, object> Issue(string service, string problem) =>
        new()
        {
            ["service"] = service,
            ["problem"] = problem,
            ["job"] = "tasks-sweep",
            ["count"] = 3,
            ["age_minutes"] = 20,
        };

    private static (string Subject, string Html) Render(
        string eventKey,
        string language,
        Dictionary<string, object> variables
    )
    {
        var seed = Seed(eventKey);
        var context = new TemplateContext();
        variables["product_name"] = "TaxOffix";
        variables["language"] = language;
        foreach (var (key, value) in variables)
            context.SetValue(key, value);

        return (
            Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
            Parser.Parse(seed.Html).Render(context, NullEncoder.Default)
        );
    }
}
