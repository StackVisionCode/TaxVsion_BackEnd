using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Seed;

/// <summary>
/// PB-14 (D-95): aviso mensual a los administradores con los clientes archivados que llevan los años configurados sin
/// actividad. Dice cuántos y enlaza la lista; no nombra clientes. Nada se borra solo. Plantilla de sistema.
/// </summary>
public static partial class NotificationTemplateSeedSource
{
    /// <summary>v61 (por plantilla): plantilla nueva.</summary>
    private const int ArchivedClientsReviewVersion = 61;

    private static NotificationTemplateSeed ArchivedClientsReview { get; } =
        new(
            EventKey: "customer.archived_clients_review_due.v1",
            TemplateKey: "customer.archived_clients_review_due",
            Name: "Clients — Archived clients to review",
            Subject: "{{ client_count }} archived clients to review",
            Html: WalletShell(
                NoticeHeader("Clients", "#23384B", "Archived clients to review"),
                WalletParagraph(
                    "{{ client_count }} archived clients in your office have had no activity for {{ inactive_years }} years or more."
                ),
                WalletParagraph(
                    "Archiving keeps everything. Review the list and, for the clients you no longer need to keep, use Delete client on their profile. Nothing is deleted automatically."
                ),
                WalletButton("{{ action_url }}", "Review the list"),
                WalletNote(
                    "You're receiving this because you're an administrator of your office on {{ product_name }}."
                )
            ),
            Variables:
            [
                ("client_count", VariableType.Number, true, null, "Clientes archivados sin actividad."),
                ("inactive_years", VariableType.Number, true, null, "Años sin actividad configurados en la consola."),
                ("action_url", VariableType.Url, true, null, "Lista de clientes archivados para revisar en el CRM."),
                NoticeProductName,
            ],
            ContentVersion: ArchivedClientsReviewVersion
        );
}
