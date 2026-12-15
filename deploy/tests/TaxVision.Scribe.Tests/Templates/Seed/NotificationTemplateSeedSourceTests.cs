using System.Text.RegularExpressions;
using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// Recorre los 27 seeds: cada Html/Subject debe parsear como Fluid (caza typos en {% if %}/{{ }}),
/// el Html debe pasar el preflight de seguridad, y ninguno debe seguir mencionando la marca vieja.
/// </summary>
public sealed class NotificationTemplateSeedSourceTests
{
    private static readonly FluidParser Parser = new();
    private static readonly EmailHtmlSafetyValidator Validator = new();

    [Fact]
    public void All_seed_html_and_subjects_parse_as_fluid_and_pass_safety()
    {
        foreach (var seed in NotificationTemplateSeedSource.All)
        {
            Assert.True(Parser.TryParse(seed.Html, out _, out var htmlError), $"{seed.TemplateKey} HTML: {htmlError}");
            Assert.True(
                Parser.TryParse(seed.Subject, out _, out var subjectError),
                $"{seed.TemplateKey} subject: {subjectError}"
            );

            var outcome = Validator.Validate(seed.Html);
            Assert.True(
                outcome.IsAcceptable,
                $"{seed.TemplateKey}: {string.Join(", ", outcome.Errors.Select(e => e.Message))}"
            );
        }
    }

    [Fact]
    public void Template_and_event_keys_are_unique()
    {
        var all = NotificationTemplateSeedSource.All;

        Assert.Empty(all.GroupBy(s => s.TemplateKey).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(all.GroupBy(s => s.EventKey).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Theory]
    [InlineData("tenant.purge_notice_due", 56)]
    [InlineData("demo.needs_reschedule.v1", 52)]
    [InlineData("cloudstorage.dmca_notice_recorded", 53)]
    [InlineData("platform.ops_alert", 53)]
    public void Recent_platform_templates_keep_their_own_key_and_version(string templateKey, int version)
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.TemplateKey == templateKey);

        Assert.True(seed.ContentVersion >= version, $"{templateKey}: ContentVersion {seed.ContentVersion} < {version}");
    }

    // F2-04 (CP-04): el aviso de purga no promete borrar "todo"; dice qué se conserva por ley.
    [Fact]
    public void Purge_notice_says_what_is_kept_by_law()
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.TemplateKey == "tenant.purge_notice_due");

        Assert.DoesNotContain("all of its data", seed.Html);
        Assert.Contains("invoices and receipts", seed.Html);
        Assert.Contains("consents", seed.Html);
        Assert.Contains("signatures", seed.Html);
    }

    // CP-03 (D-12 y D-78): el aviso de cierre manda a exportar desde la pantalla, no a soporte, y distingue la prueba vencida.
    [Fact]
    public void Closure_notice_points_to_the_export_on_the_lock_screen()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.TemplateKey == "subscription.office_closure_notice_due"
        );

        Assert.DoesNotContain("contact support", seed.Html);
        Assert.Contains("Request data export", seed.Html);
        Assert.Contains("is_trial_ended", seed.Html);
        Assert.Contains(seed.Variables, variable => variable.Name == "is_trial_ended");
        Assert.True(seed.ContentVersion >= 58);
    }

    // CP-08 (D-45): al cerrarse la oficina, el correo lleva a la pantalla de exportación y dice hasta cuándo.
    [Fact]
    public void Office_closed_notice_links_to_the_export_screen_until_the_window_ends()
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.TemplateKey == "tenant.office_closed");

        Assert.Equal("tenant.office_closed.v1", seed.EventKey);
        Assert.Contains("href=\"{{ export_url }}\"", seed.Html);
        Assert.Contains("{{ export_until_date }}", seed.Html);
        Assert.Contains("except the records we must keep by law", seed.Html);
        Assert.Contains(seed.Variables, v => v.Name == "export_until_date" && v.Type == VariableType.Date);
        Assert.Contains(seed.Variables, v => v.Name == "export_url" && v.Type == VariableType.Url && !v.Required);
        Assert.Equal(SenderPolicy.SystemOnly, NotificationTemplateSeedSource.DeclaredSenderPolicy(seed.TemplateKey));
    }

    // CP-09 (D-91): al cliente del portal de la oficina cerrada, hasta cuándo puede entrar a descargar lo suyo.
    [Fact]
    public void Closed_office_portal_notice_links_to_the_portal_login_until_the_download_window_ends()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.TemplateKey == "auth.closed_office_portal_notice"
        );

        Assert.Equal("auth.closed_office_portal_notice.v1", seed.EventKey);
        Assert.Contains("href=\"{{ login_url }}\"", seed.Html);
        Assert.Contains("only to download your documents and receipts", seed.Html);
        Assert.Contains(
            seed.Variables,
            v => v.Name == "access_until_date" && v.Type == VariableType.Date && v.Required
        );
        Assert.Contains(seed.Variables, v => v.Name == "login_url" && v.Type == VariableType.Url && v.Required);
        Assert.Contains(seed.Variables, v => v.Name == "first_name" && !v.Required);
        Assert.Equal(SenderPolicy.SystemBranded, NotificationTemplateSeedSource.DeclaredSenderPolicy(seed.TemplateKey));
    }

    [Fact]
    public void No_seed_still_mentions_the_old_brand()
    {
        foreach (var seed in NotificationTemplateSeedSource.All)
        {
            Assert.DoesNotContain("TaxVision", seed.Html);
            Assert.DoesNotContain("TaxVision", seed.Subject);
        }
    }

    [Fact]
    public void Client_form_push_seeds_are_text_only_safe_and_render_within_limits()
    {
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "task.form_request_assigned.push.v1",
            "task.form_request_returned.push.v1",
            "task.form_request_reminder.push.v1",
            "task.form_attachment_rejected.push.v1",
            "task.form_request_completed.push.v1",
            "task.form_request_submitted.push.v1",
            "task.form_action_failed.push.v1",
        };
        var seeds = NotificationTemplateSeedSource.All.Where(seed => seed.Channel == TemplateChannel.Push).ToArray();

        Assert.True(expected.SetEquals(seeds.Select(seed => seed.EventKey)));
        foreach (var seed in seeds)
        {
            Assert.Equal(string.Empty, seed.Html);
            Assert.False(string.IsNullOrWhiteSpace(seed.Text));
            Assert.DoesNotContain("| raw", seed.Subject + seed.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"https?://|www\.", seed.Subject + seed.Text);
            Assert.DoesNotContain(
                seed.Variables,
                variable => variable.Name is "form_title" or "customer_name" or "email" or "token" or "message"
            );
            AssertRenderedLimits(seed, "En", isOverdue: false);
            AssertRenderedLimits(seed, "Es", isOverdue: true);
        }
    }

    private static void AssertRenderedLimits(NotificationTemplateSeed seed, string language, bool isOverdue)
    {
        var context = new TemplateContext();
        context.SetValue("language", language);
        context.SetValue("is_overdue", isOverdue);
        var subject = Parser.Parse(seed.Subject).Render(context);
        var text = Parser.Parse(seed.Text!).Render(context);

        Assert.InRange(subject.Length, 1, 65);
        Assert.InRange(text.Length, 1, 180);
    }

    [Theory]
    [InlineData("task.form_access_link.v1", "Formulario seguro", "Abrir formulario seguro")]
    [InlineData("task.form_access_code.v1", "código de verificación", "Verifica tu identidad")]
    [InlineData("task.form_request_assigned.v1", "Acción requerida", "Abrir formulario")]
    [InlineData("task.form_request_returned.v1", "Cambios solicitados", "Inicia sesión")]
    [InlineData("task.form_request_completed.v1", "Recibido", "como completado")]
    [InlineData("task.form_attachment_rejected.v1", "No pudimos aceptar", "análisis de seguridad")]
    [InlineData("task.form_request_reminder.v1", "Recordatorio", "está vencido")]
    [InlineData("task.form_participant_returned.v1", "Cambios solicitados", "pide a tu oficina")]
    [InlineData("task.form_participant_completed.v1", "Recibido", "No necesitas hacer nada")]
    [InlineData("task.form_participant_cancelled.v1", "Cancelado", "canceló")]
    [InlineData("task.form_participant_attachment_rejected.v1", "No pudimos aceptar", "análisis de seguridad")]
    [InlineData("task.form_participant_reminder.v1", "Recordatorio", "está vencido")]
    public void Client_form_emails_for_clients_and_externals_render_in_spanish(
        string templateKey,
        string spanishSubject,
        string spanishBody
    )
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.TemplateKey == templateKey);

        var spanish = Render(seed, "Es");
        var english = Render(seed, "En");

        Assert.Contains(seed.Variables, variable => variable.Name == "language");
        Assert.Contains(spanishSubject, spanish.Subject, StringComparison.Ordinal);
        Assert.Contains(spanishBody, spanish.Html, StringComparison.Ordinal);
        Assert.DoesNotContain(spanishBody, english.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("Hi ", spanish.Html, StringComparison.Ordinal);
        var preheader = NotificationTemplateSeedSource
            .VariablesWithPreheader(seed)
            .Single(variable => variable.Name == "preheader")
            .DefaultValue!;
        Assert.NotEqual(RenderText(preheader, "Es"), RenderText(preheader, "En"));
        // Una plantilla ya sembrada que cambia sube su ContentVersion para que el seeder la republique.
        Assert.True(seed.ContentVersion > 21 || templateKey == "task.form_participant_reminder.v1");
    }

    // ---------- Grabación de reunión lista: correo al anfitrión ----------

    [Theory]
    [InlineData("En", "Your meeting recording is ready", "Open recording")]
    [InlineData("Es", "La grabación de tu reunión está lista", "Abrir grabación")]
    public void Meeting_recording_ready_email_renders_in_both_languages(string language, string heading, string button)
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "communication.meeting.recording_ready.v1"
        );
        foreach (var name in new[] { "meeting_title", "duration_minutes", "ready_at", "action_url", "language" })
            Assert.Contains(seed.Variables, v => v.Name == name);
        Assert.Contains(seed.Variables, v => v.Name == "meeting_title" && !v.Required);

        (string Subject, string Html) RenderWith(string? title)
        {
            var context = new TemplateContext();
            context.SetValue("language", language);
            context.SetValue("meeting_title", title ?? string.Empty);
            context.SetValue("duration_minutes", 10);
            context.SetValue("ready_at", "2026-11-20 10:00");
            context.SetValue("action_url", "https://office.taxoffix.io/meetings?meetingId=m1");
            context.SetValue("product_name", "TaxOffix");
            return (
                Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
                Parser.Parse(seed.Html).Render(context, NullEncoder.Default)
            );
        }

        var withTitle = RenderWith("Quarterly review");
        Assert.Contains(heading, withTitle.Html, StringComparison.Ordinal);
        Assert.Contains(button, withTitle.Html, StringComparison.Ordinal);
        Assert.Contains("Quarterly review", withTitle.Subject, StringComparison.Ordinal);
        Assert.Contains(
            "href=\"https://office.taxoffix.io/meetings?meetingId=m1\"",
            withTitle.Html,
            StringComparison.Ordinal
        );
        Assert.Contains("10 min", withTitle.Html, StringComparison.Ordinal);
        // Sin título, el asunto no queda con un hueco ("Recording ready: ").
        Assert.DoesNotContain(": ", RenderWith(null).Subject.TrimEnd() + " ", StringComparison.Ordinal);
    }

    // ---------- Externos: botón al devolver y saludo sin nombre ----------

    [Theory]
    [InlineData("En", "Review changes")]
    [InlineData("Es", "Revisar cambios")]
    public void External_changes_requested_shows_the_button_only_with_a_new_link(string language, string button)
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.TemplateKey == "task.form_participant_returned.v1"
        );
        Assert.Contains(seed.Variables, v => v.Name == "access_link" && !v.Required);
        Assert.Contains(seed.Variables, v => v.Name == "expires_at" && !v.Required);

        string RenderWith(string? link)
        {
            var context = new TemplateContext();
            context.SetValue("language", language);
            context.SetValue("form_title", "Organizer");
            context.SetValue("comment_count", 2);
            context.SetValue("access_link", link ?? string.Empty);
            context.SetValue("expires_at", "2026-12-07 10:00");
            return Parser.Parse(seed.Html).Render(context, NullEncoder.Default);
        }

        var withLink = RenderWith("https://office.taxoffix.io/forms/access#token=t");
        Assert.Contains(button, withLink, StringComparison.Ordinal);
        Assert.Contains("href=\"https://office.taxoffix.io/forms/access#token=t\"", withLink, StringComparison.Ordinal);
        Assert.DoesNotContain(button, RenderWith(null), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("task.form_access_link.v1")]
    [InlineData("task.form_participant_returned.v1")]
    [InlineData("task.form_participant_completed.v1")]
    [InlineData("task.form_participant_reminder.v1")]
    [InlineData("task.form_participant_cancelled.v1")]
    [InlineData("task.form_participant_attachment_rejected.v1")]
    public void External_emails_greet_generically_without_a_name(string templateKey)
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.TemplateKey == templateKey);

        string RenderWithoutName(string language)
        {
            var context = new TemplateContext();
            context.SetValue("language", language);
            context.SetValue("form_title", "Organizer");
            context.SetValue("comment_count", 2);
            context.SetValue("expires_at", "2026-12-07 10:00");
            context.SetValue("participant_name", string.Empty);
            return Parser.Parse(seed.Html).Render(context, NullEncoder.Default);
        }

        Assert.Contains(">Hi,<", RenderWithoutName("En"), StringComparison.Ordinal);
        Assert.Contains(">Hola,<", RenderWithoutName("Es"), StringComparison.Ordinal);
        Assert.True(seed.ContentVersion >= 41, $"{templateKey}: ContentVersion {seed.ContentVersion} < 41");
    }

    [Fact]
    public void Spanish_client_form_texts_carry_their_accents()
    {
        var unaccented = new[]
        {
            "envio ",
            "solicito ",
            "marco ",
            "sesion ",
            "revision",
            "Accion",
            "atencion",
            "esta vencido",
        };
        var seeds = NotificationTemplateSeedSource.All.Where(seed =>
            seed.TemplateKey.StartsWith("task.form_", StringComparison.Ordinal)
        );

        foreach (var seed in seeds)
        {
            var spanish = Render(seed, "Es");
            var content = $"{spanish.Subject} {spanish.Html} {spanish.Text}";
            foreach (var word in unaccented)
                Assert.DoesNotContain(word, content, StringComparison.Ordinal);
        }
    }

    private static string RenderText(string source, string language)
    {
        var context = new TemplateContext();
        context.SetValue("language", language);
        return Parser.Parse(source).Render(context, NullEncoder.Default);
    }

    private static (string Subject, string Html, string Text) Render(NotificationTemplateSeed seed, string language)
    {
        var context = new TemplateContext();
        context.SetValue("language", language);
        context.SetValue("is_overdue", true);
        context.SetValue("customer_name", "Ana");
        context.SetValue("participant_name", "Ana");
        context.SetValue("request_title", "Organizer");
        context.SetValue("form_title", "Organizer");
        context.SetValue("comment_count", 2);
        context.SetValue("due_date", "2026-11-01");
        context.SetValue("has_message", true);
        context.SetValue("file_extension", "pdf");
        context.SetValue("client_message", "The file couldn't be accepted because our security scan flagged it.");
        context.SetValue(
            "client_message_es",
            "No pudimos aceptar el archivo porque nuestro análisis de seguridad lo marcó."
        );
        context.SetValue("code", "123456");
        context.SetValue("expires_at", "2026-11-01 10:00");
        return (
            Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
            Parser.Parse(seed.Html).Render(context, NullEncoder.Default),
            seed.Text is null ? string.Empty : Parser.Parse(seed.Text).Render(context, NullEncoder.Default)
        );
    }

    [Fact]
    public void Attendee_added_has_its_own_template_that_says_who_added_you()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "calendar.appointment_attendee_added.v1"
        );
        Assert.Equal("calendar.appointment_attendee_added.v1", seed.TemplateKey);
        Assert.Contains("added you", seed.Html);

        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
        Assert.Empty(used.Except(declared));
        Assert.True(seed.ContentVersion >= 26, $"ContentVersion {seed.ContentVersion} < 26");
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
    }

    [Fact]
    public void Meeting_invitation_template_is_seeded_with_its_keys_and_a_preheader()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "communication.meeting.invitation_created.v1"
        );
        Assert.Equal("communication.meeting.invitation", seed.TemplateKey);
        // El join_link es la variable que lleva al subdominio correcto del tenant (bug prod #1).
        Assert.Contains(seed.Variables, v => v.Name == "join_link");

        var withPreheader = NotificationTemplateSeedSource.VariablesWithPreheader(seed);
        Assert.Contains(withPreheader, v => v.Name == "preheader");
    }

    [Fact]
    public void Partial_copy_subject_does_not_expose_internal_progress_state()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "sig.partial_copy_ready.v1"
        );

        Assert.DoesNotContain("in progress", seed.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("en progreso", seed.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.True(seed.ContentVersion >= 16);
    }

    // ---------- Cobro automático fallido: un correo por intento, con dos variantes ----------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_charge_template_renders_the_retry_and_the_final_variants(bool isFinal)
    {
        var seed = FailedChargeSeed();
        var context = new TemplateContext();
        foreach (var (name, value) in FailedChargeVariables(isFinal))
            context.SetValue(name, value);

        var subject = Parser.Parse(seed.Subject).Render(context);
        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Contains("Go to Manage subscription", html);
        Assert.Contains("https://www.taxoffix.io/account/plan", html);
        Assert.Contains("Visa ending in 4242", html);
        Assert.Contains("Professional plan", html);
        Assert.Contains("Your bank declined the charge.", html);
        if (isFinal)
        {
            Assert.StartsWith("Final notice:", subject);
            Assert.Contains("As a result,", html);
            Assert.Contains("your subscription has been suspended", html);
            Assert.DoesNotContain("Next attempt", html);
        }
        else
        {
            Assert.StartsWith("Action needed:", subject);
            Assert.Contains("Next attempt", html);
            Assert.Contains("October 23, 2026", html);
            Assert.Contains("2 of 4", html);
            Assert.DoesNotContain("As a result,", html);
        }
    }

    // Sin tarjeta conocida (p. ej. no había ninguna guardada) no se inventan "card ending in".
    [Fact]
    public void Failed_charge_template_without_a_known_card_does_not_mention_one()
    {
        var context = new TemplateContext();
        foreach (var (name, value) in FailedChargeVariables(isFinal: true))
            context.SetValue(name, name == "has_card" ? false : value);

        var html = Parser.Parse(FailedChargeSeed().Html).Render(context);

        Assert.DoesNotContain("ending in", html);
        Assert.Contains("your account", html);
    }

    // Toda variable que usa la plantilla tiene que estar declarada (Scribe rechaza las no declaradas al publicar).
    [Fact]
    public void Failed_charge_template_declares_every_variable_it_uses_and_was_republished()
    {
        var seed = FailedChargeSeed();
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
        // Cambió el contenido: sin subir la versión el seeder no republica y seguiría saliendo el correo viejo.
        Assert.True(seed.ContentVersion >= 18);
    }

    // ---------- D11 del plan único: aviso de cambio de condiciones del plan ----------

    [Fact]
    public void Plan_terms_change_template_says_what_changes_and_when_and_declares_its_variables()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "subscription.version_change_scheduled.v1"
        );
        Assert.Equal("subscription.version_change_scheduled", seed.TemplateKey);

        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
        Assert.Empty(used.Except(declared));

        var context = new TemplateContext();
        foreach (
            var (name, value) in new (string, object)[]
            {
                ("first_name", "Carlos"),
                ("plan_name", "Pro"),
                ("change_date", "December 15, 2026"),
                ("change_summary", "price $129.00 → $99.00 per month"),
                ("manage_url", "https://acme.taxoffix.io/account/manage-subscription"),
                ("product_name", "TaxOffix"),
            }
        )
            context.SetValue(name, value);

        var subject = Parser.Parse(seed.Subject).Render(context);
        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Contains("December 15, 2026", subject);
        Assert.Contains("price $129.00 → $99.00 per month", html);
        Assert.Contains("December 15, 2026", html);
        Assert.Contains("https://acme.taxoffix.io/account/manage-subscription", html);
        Assert.NotNull(NotificationTemplateSeedSource.VariablesWithPreheader(seed));
    }

    private static NotificationTemplateSeed FailedChargeSeed() =>
        Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "subscription.recurring_charge_failed.v1"
        );

    private static IEnumerable<(string Name, object Value)> FailedChargeVariables(bool isFinal) =>
        [
            ("first_name", "Carlos"),
            ("item_description", "Professional plan"),
            ("amount", "$49.00"),
            ("has_card", true),
            ("card_brand", "Visa"),
            ("card_last4", "4242"),
            ("attempt_number", isFinal ? "4" : "2"),
            ("max_attempts", "4"),
            ("is_final", isFinal),
            ("next_retry_date", isFinal ? "" : "October 23, 2026"),
            ("friendly_reason", "Your bank declined the charge."),
            ("suspension_effect", "your subscription has been suspended and your team can no longer sign in"),
            ("manage_url", "https://www.taxoffix.io/account/plan"),
            ("product_name", "TaxOffix"),
        ];

    // ---------- Respuesta a la cita (RSVP): botones solo con enlace, versión subida para republicar ----------

    [Theory]
    [InlineData("calendar.appointment_scheduled.v1")]
    [InlineData("calendar.appointment_attendee_added.v1")]
    [InlineData("calendar.appointment_rescheduled.v1")]
    [InlineData("communication.meeting.invitation_created.v1")]
    public void Appointment_emails_show_the_rsvp_buttons_only_with_a_link(string eventKey)
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.EventKey == eventKey);
        Assert.True(seed.ContentVersion >= 27, $"{seed.TemplateKey}: ContentVersion {seed.ContentVersion} < 27");
        Assert.Contains(seed.Variables, v => v.Name == "rsvp_accept_link" && !v.Required);

        string RenderWith(string? link)
        {
            var context = new TemplateContext();
            foreach (var variable in seed.Variables)
                context.SetValue(variable.Name, variable.Type == VariableType.Bool ? false : "x");
            context.SetValue("rsvp_accept_link", link ?? string.Empty);
            context.SetValue("rsvp_maybe_link", link is null ? string.Empty : link + "-maybe");
            context.SetValue("rsvp_decline_link", link is null ? string.Empty : link + "-decline");
            return Parser.Parse(seed.Html).Render(context, NullEncoder.Default);
        }

        var withLink = RenderWith("https://manfer.taxoffix.io/rsvp#token=t&answer=accepted");
        Assert.Contains("Will you attend?", withLink);
        Assert.Contains("href=\"https://manfer.taxoffix.io/rsvp#token=t&answer=accepted\"", withLink);
        Assert.Contains("Decline", withLink);
        Assert.DoesNotContain("Will you attend?", RenderWith(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Appointment_updated_says_what_changed_and_keeps_the_old_title(bool titleChanged)
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "calendar.appointment_updated.v1"
        );
        Assert.True(seed.ContentVersion >= 28);
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
        Assert.Empty(used.Except(declared));

        var context = new TemplateContext();
        context.SetValue("appointment_title", "Revisión final");
        context.SetValue("previous_title", titleChanged ? "Consulta inicial" : string.Empty);
        context.SetValue("title_changed", titleChanged);
        context.SetValue("location", "Office 2");
        context.SetValue("location_changed", true);
        context.SetValue("description", string.Empty);
        context.SetValue("description_changed", false);
        context.SetValue("start_local", "2026-11-20 10:00");
        context.SetValue("time_zone", "America/New_York");
        context.SetValue("portal_link", "https://manfer.taxoffix.io");
        context.SetValue("product_name", "TaxOffix");
        var html = Parser.Parse(seed.Html).Render(context, NullEncoder.Default);

        Assert.Contains("Revisión final", html);
        Assert.Contains("Office 2", html);
        Assert.Contains("2026-11-20 10:00", html);
        if (titleChanged)
            Assert.Contains("Consulta inicial", html);
        else
            Assert.DoesNotContain("Before:", html);
    }

    // ---------- Reuniones (F6): invitación v2, cancelación, reprogramación y recordatorio ----------

    [Theory]
    [InlineData("communication.meeting.invitation_created.v1", "communication.meeting.invitation", 27)]
    [InlineData("communication.meeting.cancelled.v1", "communication.meeting.cancelled.v1", 1)]
    [InlineData("communication.meeting.rescheduled.v1", "communication.meeting.rescheduled.v1", 1)]
    [InlineData("communication.meeting.reminder.v1", "communication.meeting.reminder.v1", 1)]
    public void Meeting_templates_declare_every_variable_they_use_and_carry_their_version(
        string eventKey,
        string templateKey,
        int minVersion
    )
    {
        var seed = Assert.Single(NotificationTemplateSeedSource.All, s => s.EventKey == eventKey);
        Assert.Equal(templateKey, seed.TemplateKey);

        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
        Assert.Empty(used.Except(declared));
        Assert.Contains("meeting_title", declared);
        Assert.True(
            seed.ContentVersion >= minVersion,
            $"{templateKey}: ContentVersion {seed.ContentVersion} < {minVersion}"
        );
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
        // SCR-PA: reuniones con la marca de la oficina, por el sistema (SystemBranded).
        Assert.Equal("tenant-base", seed.LayoutKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Meeting_invitation_renders_the_scheduled_and_the_in_progress_branches(bool inProgress)
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "communication.meeting.invitation_created.v1"
        );
        var context = new TemplateContext();
        context.SetValue("invitee_name", "Cliente");
        context.SetValue("join_link", "https://manfer.taxoffix.io/meet/abc");
        context.SetValue("expires_at", "2026-11-06 12:00");
        context.SetValue("meeting_title", "Revisión de la 1040");
        // Notification manda null y el renderer lo convierte en "" (FluidTemplateRenderer): se prueba lo que llega.
        context.SetValue("start_local", inProgress ? string.Empty : "2026-11-05 14:00");
        context.SetValue("time_zone", "America/Santo_Domingo");
        context.SetValue("duration_minutes", 45);
        context.SetValue("host_name", "María Pérez");
        context.SetValue("meeting_code", "ABC-123");
        context.SetValue("in_progress", inProgress);
        context.SetValue("product_name", "TaxOffix");

        var subject = Parser.Parse(seed.Subject).Render(context);
        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Contains("Revisión de la 1040", html);
        Assert.Contains("ABC-123", html);
        Assert.Contains("María Pérez", html);
        if (inProgress)
        {
            Assert.StartsWith("Join now:", subject);
            Assert.Contains("happening right now", html);
            Assert.DoesNotContain("When:", html);
            Assert.DoesNotContain("calendar invitation is attached", html);
        }
        else
        {
            Assert.StartsWith("Invitation:", subject);
            // La hora tipada ya trae su zona rotulada: el id IANA crudo no se repite al lado.
            Assert.Contains("When:</strong> 2026-11-05 14:00", html);
            Assert.DoesNotContain("(America/Santo_Domingo)", html);
            Assert.Contains("45 min", html);
            Assert.Contains("calendar invitation is attached", html);
            Assert.DoesNotContain("happening right now", html);
        }
    }

    /// <summary>
    /// Fluid trata "" (y es lo que el renderer manda por un null) como verdadero: un <c>{% if x %}</c> a
    /// secas pintaría "When:" vacío. Las filas opcionales comparan con <c>blank</c>, que cubre "" y nil.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Meeting_optional_rows_are_hidden_for_null_and_empty_values(string? missing)
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "communication.meeting.reminder.v1"
        );
        var context = new TemplateContext();
        context.SetValue("meeting_title", "Revisión de la 1040");
        context.SetValue("minutes_before", 15);
        context.SetValue("start_local", missing);
        context.SetValue("host_name", missing);
        context.SetValue("meeting_code", missing);
        context.SetValue("duration_minutes", missing);
        context.SetValue("product_name", "TaxOffix");

        var html = Parser.Parse(seed.Html).Render(context);

        Assert.DoesNotContain("When:", html);
        Assert.DoesNotContain("Host:", html);
        Assert.DoesNotContain("Meeting code:", html);
        Assert.DoesNotContain("enter the meeting code", html);
    }

    [Fact]
    public void Meeting_rescheduled_template_shows_the_previous_and_the_new_time()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            s => s.EventKey == "communication.meeting.rescheduled.v1"
        );
        var context = new TemplateContext();
        context.SetValue("meeting_title", "Revisión de la 1040");
        context.SetValue("previous_local", "2026-11-05 14:00");
        context.SetValue("new_local", "2026-11-05 16:00");
        context.SetValue("time_zone", "America/Santo_Domingo");
        context.SetValue("product_name", "TaxOffix");

        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Contains("Previously:", html);
        Assert.Contains("2026-11-05 14:00", html);
        Assert.Contains("New time:", html);
        Assert.Contains("2026-11-05 16:00", html);
    }

    [Fact]
    public void Retired_templates_without_a_trigger_are_no_longer_seeded()
    {
        // F7: sin disparador; sus filas quedan Deprecated, no se borran.
        Assert.DoesNotContain(NotificationTemplateSeedSource.All, item => item.EventKey == "sig.certificate_ready.v1");
        Assert.Contains("sig.certificate.v1", NotificationTemplateSeedSource.RetiredTemplateKeys);
        Assert.Contains("subscription.payment_failed", NotificationTemplateSeedSource.RetiredTemplateKeys);
    }

    // ---------- F4 Cumplimiento: revisión anual del WISP ----------

    [Fact]
    public void Wisp_review_template_declares_every_variable_it_uses_and_carries_version_23()
    {
        var seed = WispSeed();
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
        Assert.Equal("tenant.wisp_review_due.v1", seed.TemplateKey);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        // Versión propia por encima del default (22): sin eso el seeder no la publicaría sobre una guardada.
        Assert.True(seed.ContentVersion >= 23, $"ContentVersion {seed.ContentVersion} < 23");
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
    }

    [Theory]
    [InlineData(false, "Your security plan review is due November 30, 2026", "is due on")]
    [InlineData(true, "Your security plan review is overdue", "was due on")]
    public void Wisp_review_template_renders_both_stages(bool isOverdue, string subject, string bodyFragment)
    {
        var seed = WispSeed();
        var context = new TemplateContext();
        context.SetValue("is_overdue", isOverdue);
        context.SetValue("due_date", "November 30, 2026");
        context.SetValue("settings_url", "https://manfer.taxoffix.io/company/settings#compliance");
        context.SetValue("product_name", "TaxOffix");

        var renderedSubject = Parser.Parse(seed.Subject).Render(context);
        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Equal(subject, renderedSubject);
        Assert.Contains(bodyFragment, html);
        Assert.Contains("<strong style=\"color:#23384B;\">November 30, 2026</strong>", html);
        Assert.Contains("FTC Safeguards Rule", html);
        Assert.Contains("at least once a year", html);
        Assert.Contains("Office settings &rarr; Compliance", html);
        Assert.Contains("href=\"https://manfer.taxoffix.io/company/settings#compliance\"", html);
    }

    // ---------- Growth: premio de referido acreditado ----------

    [Fact]
    public void Referral_reward_granted_template_declares_every_variable_it_uses_and_carries_version_33()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "growth.referral_reward_granted.v1"
        );
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
        Assert.Equal("referral.reward.granted", seed.TemplateKey);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.True(seed.ContentVersion >= 33, $"ContentVersion {seed.ContentVersion} < 33");
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");

        var context = new TemplateContext();
        context.SetValue("amount_label", "$9.90");
        context.SetValue("wallet_url", "https://acme.taxoffix.io/wallet");
        context.SetValue("product_name", "TaxOffix");
        Assert.Equal("Your $9.90 referral reward is in your Wallet", Parser.Parse(seed.Subject).Render(context));
        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Contains("$9.90", html);
        Assert.Contains("href=\"https://acme.taxoffix.io/wallet\"", html);
    }

    // F1-03 (PW-08): el saldo del Wallet sirve para enviar campañas y SMS, no para pagar el plan.
    [Fact]
    public void Referral_reward_email_does_not_promise_a_plan_payment()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "growth.referral_reward_granted.v1"
        );
        var preheader = Assert
            .Single(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader")
            .DefaultValue;

        foreach (var text in new[] { seed.Html, preheader ?? string.Empty })
        {
            Assert.DoesNotContain("payment", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pago", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("send campaigns and text messages", seed.Html);
        Assert.Contains("enviar campañas y mensajes de texto", seed.Html);
    }

    // ---------- Subscription: fin de un descuento de N meses ----------

    [Fact]
    public void Discount_ending_template_declares_every_variable_it_uses_and_carries_version_34()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "subscription.discount_ending.v1"
        );
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
        Assert.Equal("subscription.discount_ending", seed.TemplateKey);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.True(seed.ContentVersion >= 34, $"ContentVersion {seed.ContentVersion} < 34");
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");

        var context = new TemplateContext();
        context.SetValue("discount_label", "20%");
        context.SetValue("days_left", "7");
        context.SetValue("billing_url", "https://acme.taxoffix.io");
        context.SetValue("product_name", "TaxOffix");
        Assert.Equal("Your 20% discount ends in 7 days", Parser.Parse(seed.Subject).Render(context));
        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Contains("regular price", html);
        Assert.Contains("href=\"https://acme.taxoffix.io\"", html);
    }

    // ---------- Recibos con descuento: cobro automático y alta ----------

    [Fact]
    public void Recurring_charge_template_shows_the_discount_and_carries_version_35()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "subscription.recurring_charge.v1"
        );
        AssertDeclaresEveryVariable(seed);
        Assert.True(seed.ContentVersion >= 35, $"ContentVersion {seed.ContentVersion} < 35");

        var context = new TemplateContext();
        context.SetValue("first_name", "Ada");
        context.SetValue("amount", "12.00");
        context.SetValue("item_description", "Subscription renewal");
        context.SetValue("discount_amount", "3.00");
        context.SetValue("discount_label", "Promo code SPRI...0420 - 20% off");
        context.SetValue("receipt_url", "https://acme.taxoffix.io/account/billing");
        context.SetValue("manage_url", "https://acme.taxoffix.io/account/manage-subscription");
        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Contains("Subscription renewal", html);
        Assert.Contains("Promo code SPRI...0420 - 20% off", html);
        Assert.Contains("$3.00", html);
        Assert.Contains("href=\"https://acme.taxoffix.io/account/billing\"", html);
    }

    [Fact]
    public void Recurring_charge_template_without_discount_does_not_mention_one()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "subscription.recurring_charge.v1"
        );
        var context = new TemplateContext();
        context.SetValue("amount", "15.00");
        context.SetValue("item_description", "Subscription renewal");

        Assert.DoesNotContain("discount", Parser.Parse(seed.Html).Render(context), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Registration_ready_template_shows_the_list_price_and_the_discount_and_carries_version_35()
    {
        var seed = Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "onboarding.registration_ready.v1"
        );
        AssertDeclaresEveryVariable(seed);
        Assert.True(seed.ContentVersion >= 35, $"ContentVersion {seed.ContentVersion} < 35");

        var context = new TemplateContext();
        context.SetValue("first_name", "Ada");
        context.SetValue("price_formatted", "49.00 USD");
        context.SetValue("gross_formatted", "64.00 USD");
        context.SetValue("discount_formatted", "15.00 USD");
        context.SetValue("discount_summary", "Referral discount + Promo code SPRI...0420");
        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Contains("64.00 USD", html);
        Assert.Contains("15.00 USD", html);
        Assert.Contains("Referral discount + Promo code SPRI...0420", html);
    }

    // ---------- Cambio obligatorio, cuenta asegurada y contraseña cambiada (F4-L7) ----------

    // Avisos de seguridad de la cuenta: siempre por el sistema y con su marca (SCR-003).
    [Theory]
    [InlineData("auth.account_secured.v1", "auth.account-secured", "system-base")]
    [InlineData("auth.password_change_required.v1", "auth.password-change-required", "system-base")]
    [InlineData("auth.password_changed.v1", "auth.password-changed", "system-base")]
    public void Credential_state_notices_use_the_lane_of_their_content(
        string eventKey,
        string templateKey,
        string layout
    )
    {
        var seed = Seed(eventKey);

        Assert.Equal(templateKey, seed.TemplateKey);
        Assert.Equal(layout, seed.LayoutKey);
        AssertDeclaresEveryVariable(seed);
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
    }

    [Theory]
    [InlineData(null, "Action needed: your Acme Tax account was secured", "Your previous password no longer works.")]
    [InlineData("Es", "Acción necesaria: se aseguró tu cuenta de Acme Tax", "Ya no funciona tu contraseña anterior.")]
    public void Account_secured_carries_the_secure_link_and_names_only_the_office(
        string? language,
        string subject,
        string bodyFragment
    )
    {
        var context = new TemplateContext();
        context.SetValue("account_kind", "portal");
        context.SetValue("office", "Acme Tax");
        context.SetValue("reset_link", "https://acme.taxoffix.io/portal/client/auth/reset-password/new?token=t");
        context.SetValue("expires_at", "on Nov 27");
        context.SetValue("product_name", "TaxOffix");
        if (language is not null)
            context.SetValue("language", language);
        var seed = Seed("auth.account_secured.v1");

        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        Assert.Contains(bodyFragment, html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://acme.taxoffix.io/portal/client/auth/reset-password/new?token=t\"", html);
    }

    [Theory]
    [InlineData(null, "Acme Tax asks you to update your password", "Sign in to Acme Tax")]
    [InlineData("Es", "Acme Tax te pide actualizar tu contraseña", "Iniciar sesión en Acme Tax")]
    public void Password_change_required_links_to_the_office_sign_in(string? language, string subject, string button)
    {
        var context = new TemplateContext();
        context.SetValue("account_kind", "workspace");
        context.SetValue("tenant_name", "Acme Tax");
        context.SetValue("sign_in_link", "https://acme.taxoffix.io/login");
        context.SetValue("product_name", "TaxOffix");
        if (language is not null)
            context.SetValue("language", language);
        var seed = Seed("auth.password_change_required.v1");

        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        Assert.Contains(button, html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://acme.taxoffix.io/login\"", html);
    }

    // Sin nombre de la oficina en la proyección, el texto dice "your office"; sin host, no hay botón.
    [Fact]
    public void Password_changed_without_office_name_or_link_still_reads_well()
    {
        var context = new TemplateContext();
        context.SetValue("account_kind", "workspace");
        context.SetValue("product_name", "TaxOffix");
        var seed = Seed("auth.password_changed.v1");

        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Equal("Your password was changed", Parser.Parse(seed.Subject).Render(context));
        Assert.Contains("your office", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=", html, StringComparison.Ordinal);
    }

    private static void AssertDeclaresEveryVariable(NotificationTemplateSeed seed)
    {
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
    }

    // ---------- Avisos del retiro de empleados (offboard) ----------

    public static TheoryData<string> OffboardingNoticeKeys =>
        new()
        {
            "tenant.security_coordinator_vacated.v1",
            "campaign.schedules_paused_on_offboarding.v1",
            "sig.preparer_attention_required.v1",
            "sig.preparer_changed.v1",
            "sig.links_expiration_assigned.v1",
            "storage.cloud_connection_review_required.v1",
            "connectors.office_mailbox_review_required.v1",
        };

    [Theory]
    [MemberData(nameof(OffboardingNoticeKeys))]
    public void Offboarding_templates_declare_every_variable_and_carry_their_own_version(string key)
    {
        var seed = Seed(key);
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
        Assert.Equal(key, seed.TemplateKey);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        // Versión explícita por encima del default (22) y del WISP (23): sin eso el seeder no la publica.
        // v37: salen en el idioma de quien lee.
        Assert.True(seed.ContentVersion >= 24, $"ContentVersion {seed.ContentVersion} < 24");
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
        // Copy para la oficina: sin "tenant" ni códigos de permisos.
        Assert.DoesNotContain("tenant", seed.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".manage", seed.Html);
    }

    [Theory]
    [InlineData(1, "A scheduled campaign was paused", "we paused it:")]
    [InlineData(2, "2 scheduled campaigns were paused", "we paused them:")]
    public void Campaign_pause_template_lists_the_campaigns(int count, string subject, string fragment)
    {
        var seed = Seed("campaign.schedules_paused_on_offboarding.v1");
        var context = new TemplateContext();
        context.SetValue("campaign_count", count);
        context.SetValue(
            "campaign_names",
            count == 1 ? new[] { "Spring promo" } : new[] { "Spring promo", "Tax tips" }
        );
        context.SetValue("campaigns_url", "https://manfer.taxoffix.io/campaigns");
        context.SetValue("product_name", "TaxOffix");

        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Contains(fragment, html);
        Assert.Contains(count == 1 ? "Spring promo<" : "Spring promo, Tax tips<", html);
        Assert.Contains("href=\"https://manfer.taxoffix.io/campaigns\"", html);
    }

    [Theory]
    [InlineData(
        "PreparerCleared",
        "Choose a new preparer for “Smith 1040”",
        "Choose a new preparer before you send it."
    )]
    [InlineData(
        "PreparerChangeBlocked",
        "“Smith 1040” needs a new preparer",
        "Change the preparer so the return can be signed."
    )]
    [InlineData("UnsentRequestKept", "Review the unsent request “Smith 1040”", "hasn't been sent")]
    [InlineData("Other", "“Smith 1040” needs your attention", "Open it to see what needs to change.")]
    public void Preparer_attention_template_follows_the_reason(string reason, string subject, string fragment)
    {
        var seed = Seed("sig.preparer_attention_required.v1");
        var context = new TemplateContext();
        context.SetValue("reason", reason);
        context.SetValue("request_title", "Smith 1040");
        context.SetValue("request_url", "https://manfer.taxoffix.io/signature/requests/1");
        context.SetValue("product_name", "TaxOffix");

        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        Assert.Contains(fragment, Parser.Parse(seed.Html).Render(context));
    }

    [Theory]
    [InlineData(true, "You're now the preparer for “Smith 1040”", "You'll sign this return as its preparer.")]
    [InlineData(
        false,
        "New preparer for “Smith 1040”",
        "<strong style=\"color:#23384B;\">Dana Preparer</strong> is now the preparer"
    )]
    public void Preparer_changed_template_speaks_to_the_preparer_or_the_author(
        bool isNewPreparer,
        string subject,
        string fragment
    )
    {
        var seed = Seed("sig.preparer_changed.v1");
        var context = new TemplateContext();
        context.SetValue("is_new_preparer", isNewPreparer);
        context.SetValue("is_offboarding", true);
        context.SetValue("request_title", "Smith 1040");
        context.SetValue("preparer_name", "Dana Preparer");
        context.SetValue("request_url", "https://manfer.taxoffix.io/signature/requests/1");
        context.SetValue("product_name", "TaxOffix");

        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Contains("is no longer with your office.", html);
        Assert.Contains(fragment, html);
    }

    [Fact]
    public void Cloud_and_mailbox_templates_say_why_and_link_to_the_fix()
    {
        var cloud = new TemplateContext();
        cloud.SetValue("provider_name", "Google Drive");
        cloud.SetValue("account_email", "docs@office.test");
        cloud.SetValue("reason", "AccountOfOffboardedUser");
        cloud.SetValue("storage_url", "https://manfer.taxoffix.io/storage");
        var cloudSeed = Seed("storage.cloud_connection_review_required.v1");
        Assert.Equal("Reconnect your office's Google Drive connection", Parser.Parse(cloudSeed.Subject).Render(cloud));
        var cloudHtml = Parser.Parse(cloudSeed.Html).Render(cloud);
        Assert.Contains("which belongs to someone who's no longer with your office", cloudHtml);
        Assert.Contains("href=\"https://manfer.taxoffix.io/storage\"", cloudHtml);

        var mailbox = new TemplateContext();
        mailbox.SetValue("mailbox_email", "front@office.test");
        mailbox.SetValue("reason", "ConnectedByOffboardedUser");
        mailbox.SetValue("mailbox_url", "https://manfer.taxoffix.io/email?accountId=1");
        var mailboxSeed = Seed("connectors.office_mailbox_review_required.v1");
        Assert.Equal(
            "Reconnect the office mailbox front@office.test",
            Parser.Parse(mailboxSeed.Subject).Render(mailbox)
        );
        var mailboxHtml = Parser.Parse(mailboxSeed.Html).Render(mailbox);
        Assert.Contains("was connected by someone who's no longer with your office", mailboxHtml);
        Assert.Contains("href=\"https://manfer.taxoffix.io/email?accountId=1\"", mailboxHtml);
    }

    [Fact]
    public void Offboarding_incomplete_template_lists_the_pending_areas_and_carries_its_own_version()
    {
        var seed = Seed("auth.user_offboarding_incomplete.v1");
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
        Assert.Empty(used.Except(declared));
        // Plantilla nueva: versión explícita por encima de las del retiro (24), si no el seeder no la publica.
        Assert.True(seed.ContentVersion >= 25, $"ContentVersion {seed.ContentVersion} < 25");
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");

        var context = new TemplateContext();
        context.SetValue("user_name", "Andres Hernandez");
        context.SetValue("pending_modules", new[] { "Calendar", "Chat and meetings" });
        context.SetValue("users_url", "https://manfer.taxoffix.io/company/users");
        context.SetValue("product_name", "TaxOffix");

        Assert.Equal("Andres Hernandez's offboarding didn't finish", Parser.Parse(seed.Subject).Render(context));
        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Contains("these areas haven't", html);
        Assert.Contains("Calendar, Chat and meetings", html);
        Assert.Contains("href=\"https://manfer.taxoffix.io/company/users\"", html);
        // Copy para la oficina: sin nombres internos.
        Assert.DoesNotContain("tenant", seed.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Consumer", seed.Html);

        context.SetValue("pending_modules", new[] { "Calendar" });
        Assert.Contains("this area hasn't", Parser.Parse(seed.Html).Render(context));
    }

    [Fact]
    public void Security_coordinator_template_points_to_Compliance()
    {
        var context = new TemplateContext();
        context.SetValue("settings_url", "https://manfer.taxoffix.io/company/settings#compliance");
        context.SetValue("product_name", "TaxOffix");
        var seed = Seed("tenant.security_coordinator_vacated.v1");

        var html = Parser.Parse(seed.Html).Render(context);

        Assert.Equal("Your office needs a new security coordinator", Parser.Parse(seed.Subject).Render(context));
        Assert.Contains("FTC Safeguards Rule", html);
        Assert.Contains("Office settings &rarr; Compliance", html);
        Assert.Contains("href=\"https://manfer.taxoffix.io/company/settings#compliance\"", html);
    }

    // ---------- Reset de contraseña enviado por la oficina (DM-02: con token sale por el sistema) ----------

    [Theory]
    [InlineData("workspace", null, "Acme Tax sent you a link to reset your password", "team account")]
    [InlineData("portal", null, "Acme Tax sent you a link to reset your client portal password", "Your documents")]
    [InlineData("workspace", "Es", "Acme Tax te envió un enlace para restablecer tu contraseña", "cuenta de equipo")]
    [InlineData(
        "portal",
        "Es",
        "Acme Tax te envió un enlace para restablecer tu contraseña del portal de cliente",
        "Tus documentos"
    )]
    public void Office_reset_template_names_the_office_and_never_the_administrator(
        string accountKind,
        string? language,
        string subject,
        string bodyFragment
    )
    {
        var seed = Seed("auth.password_reset_by_office.v1");
        Assert.Equal("auth.password-reset.office", seed.TemplateKey);
        // El link con token no sale por el buzón de la oficina (quedaría en Enviados).
        Assert.Equal("system-base", seed.LayoutKey);
        AssertDeclaresEveryVariable(seed);
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");

        var context = new TemplateContext();
        context.SetValue("account_kind", accountKind);
        context.SetValue("office", "Acme Tax");
        context.SetValue("reset_link", "https://acme.taxoffix.io/reset-password?token=t");
        context.SetValue("expires_at", "on Nov 27");
        context.SetValue("product_name", "TaxOffix");
        if (language is not null)
            context.SetValue("language", language);

        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        Assert.Contains(bodyFragment, html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://acme.taxoffix.io/reset-password?token=t\"", html);
        Assert.Contains(language is null ? "An office administrator at" : "Un administrador de la oficina", html);
    }

    // ---------- Reset enviado por un Owner a un operador de la consola ----------

    [Theory]
    [InlineData(
        null,
        "A Platform Owner sent you a link to reset your TaxOffix Console password",
        "another Platform Owner"
    )]
    [InlineData(
        "Es",
        "Un Owner de la plataforma te envió un enlace para restablecer tu contraseña de TaxOffix Console",
        "otro Owner de la plataforma"
    )]
    public void Operator_reset_template_speaks_of_the_console_and_never_of_an_office(
        string? language,
        string subject,
        string bodyFragment
    )
    {
        var seed = Seed("auth.password_reset_by_platform_owner.v1");
        Assert.Equal("auth.password-reset.operator", seed.TemplateKey);
        Assert.Equal("system-base", seed.LayoutKey);
        AssertDeclaresEveryVariable(seed);
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");

        var context = new TemplateContext();
        context.SetValue("reset_link", "https://console.taxoffix.io/reset-password?token=t");
        context.SetValue("expires_at", "on Nov 27");
        context.SetValue("product_name", "TaxOffix");
        if (language is not null)
            context.SetValue("language", language);

        var html = Parser.Parse(seed.Html).Render(context);
        Assert.Equal(subject, Parser.Parse(seed.Subject).Render(context));
        Assert.Contains(bodyFragment, html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://console.taxoffix.io/reset-password?token=t\"", html);
        Assert.DoesNotContain("An office administrator", html, StringComparison.Ordinal);
        Assert.DoesNotContain("oficina", html, StringComparison.Ordinal);
    }

    private static NotificationTemplateSeed Seed(string key) =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == key);

    private static NotificationTemplateSeed WispSeed() =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == "tenant.wisp_review_due.v1");
}
