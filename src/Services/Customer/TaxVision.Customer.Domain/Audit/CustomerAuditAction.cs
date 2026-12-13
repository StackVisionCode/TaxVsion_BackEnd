namespace TaxVision.Customer.Domain.Audit;

/// <summary>Nombres de acción estables para <see cref="CustomerAuditLog"/> — mismo criterio que AuthAuditAction en Auth.</summary>
public static class CustomerAuditAction
{
    public const string FiscalProfileTaxIdentifierRevealed = "customer.fiscalprofile.tax_identifier_revealed";

    // P-13 — perfil actualizado desde un formulario de cliente (sin valores en Details).
    public const string ProfileUpdatedFromForm = "customer.profile.updated_from_form";
    public const string FiscalProfileUpdatedFromForm = "customer.fiscalprofile.updated_from_form";

    // DV2-23b — CSV del directorio por el TenantAdmin (sin cliente puntual; Details solo lleva filas y filtro).
    public const string DirectoryExported = "customer.directory.exported";

    // CP-08 (D-45): archivo cifrado con los identificadores completos, y cada descarga de su enlace.
    public const string FullTaxIdsExported = "customer.directory.full_tax_ids_exported";
    public const string FullTaxIdsExportDownloaded = "customer.directory.full_tax_ids_downloaded";

    // F3-02 (SP-18): reporte de una importación descargado (Details: importación y formato).
    public const string ImportReportDownloaded = "customer.import.report_downloaded";

    // F3-02 (SP-29): el SSN/EIN de la ficha se reemplazó por otro (sin valores en Details).
    public const string FiscalProfileTaxIdentifierReplaced = "customer.fiscalprofile.tax_identifier_replaced";

    // F3-02 (SP-35): alguien del personal abrió la ficha de un cliente (sin datos en Details).
    public const string RecordViewed = "customer.record.viewed";
}
