using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// V2-F7-L03 (DV2-07): la demo quedó «para reprogramar» (su anfitrión dejó de atender y nadie más estaba libre). Al
/// visitante, el enlace para elegir otra hora y el plazo; sin el enlace de la reunión, porque esa hora ya no va.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v52 (por plantilla): plantilla nueva del aviso «elige otra hora» de la demo pública.</summary>
    private const int PublicDemoNeedsRescheduleVersion = 52;

    private static NotificationTemplateSeed PublicDemoNeedsReschedule { get; } =
        new(
            EventKey: "demo.needs_reschedule.v1",
            TemplateKey: "demo.needs_reschedule.v1",
            Name: "Public demo — Needs a new time (visitor)",
            Subject: Bilingual(
                "Elige otro horario para tu demo de {{ product_name }}",
                "Pick a new time for your {{ product_name }} demo"
            ),
            Html: DemoTable(
                DemoEyebrow(Bilingual("Tu demo", "Your demo")),
                DemoTitle(Bilingual("Necesitamos otro horario", "We need a new time")),
                DemoParagraph(
                    Bilingual(
                        "Hola {{ first_name }}, quien iba a darte la demo ya no puede a esta hora y nadie más del equipo está libre. Esta hora ya no va:",
                        "Hi {{ first_name }}, the person giving your demo can no longer make it and no one else on the team is free at this time. This time is off:"
                    )
                ),
                DemoBox(DemoWhen),
                DemoButton("{{ manage_url }}", Bilingual("Elegir otro horario", "Pick a new time")),
                DemoNote(
                    Bilingual(
                        "Si no eliges otro horario antes del {{ reschedule_by_local }}, la cancelaremos. Este enlace reemplaza a los anteriores.",
                        "If you don't pick a new time by {{ reschedule_by_local }}, we'll cancel it. This link replaces the previous ones."
                    )
                )
            ),
            Variables:
            [
                .. DemoCommonVariables,
                (
                    "date_local",
                    VariableType.String,
                    true,
                    null,
                    "Original demo date in the visitor's time zone and language."
                ),
                ("time_local", VariableType.String, true, null, "Original demo start time in the visitor's time zone."),
                ("time_zone_label", VariableType.String, true, null, "Readable time zone of the visitor."),
                ("duration_minutes", VariableType.Number, false, "30", "Demo length in minutes."),
                ("manage_url", VariableType.Url, true, null, "Link to pick a new time (carries the visitor's secret)."),
                (
                    "reschedule_by_local",
                    VariableType.String,
                    true,
                    null,
                    "Deadline to pick a new time, in the visitor's zone."
                ),
            ],
            ContentVersion: PublicDemoNeedsRescheduleVersion
        );
}
