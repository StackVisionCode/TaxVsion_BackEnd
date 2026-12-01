namespace TaxVision.Scribe.Application.Templates.Catalog;

/// <summary>
/// Una fila de «Email templates» (solo lectura). Sin HTML fuente. <see cref="NameKey"/> es la clave i18n del CRM
/// (<c>emailSettings.templateNames.&lt;clave&gt;</c>); <see cref="Name"/> es el nombre interno, solo de respaldo.
/// </summary>
/// <param name="Category"><c>account</c>, <c>clients</c>, <c>appointments</c>, <c>signatures</c>, <c>billing</c>,
/// <c>subscription</c> o <c>team</c>.</param>
/// <param name="Audience"><c>clients</c>, <c>team</c>, <c>owner</c> o <c>newUsers</c>.</param>
/// <param name="SenderPolicy"><c>SystemOnly</c>, <c>SystemBranded</c> u <c>OfficePreferred</c>.</param>
/// <param name="Design"><c>platform</c> (system-base) u <c>office</c> (tenant-base).</param>
public sealed record TemplateCatalogItem(
    string TemplateKey,
    string NameKey,
    string Name,
    string Category,
    string Audience,
    string SenderPolicy,
    bool Overridable,
    string Design,
    int? PublishedVersion,
    DateTime? PublishedAtUtc
);
