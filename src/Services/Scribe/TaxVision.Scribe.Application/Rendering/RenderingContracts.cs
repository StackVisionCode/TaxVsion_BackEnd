using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Application.Rendering;

/// <summary>
/// Pedido de render de un evento. Carga <see cref="EventKey"/> (no un TemplateKey literal) porque
/// el primer paso del pipeline siempre es resolverlo vía EventTemplateResolver — el llamador (ej.
/// Postmaster en Fase 7) no conoce ni debe conocer qué template concreto responde a un evento.
/// LogoScope default System: un caller que no lo setea explícitamente (ej. tests previos a Fase
/// 4.5) sigue funcionando igual que antes de que existiera el logo pipeline. Audience default Staff:
/// el cliente (Client) recibe el logo del portal de la oficina.
/// </summary>
public sealed record RenderRequest(
    EventKey EventKey,
    Guid? TenantId,
    Locale? Locale,
    IReadOnlyDictionary<string, object?> Variables,
    LogoScope LogoScope = LogoScope.System,
    TemplateChannel Channel = TemplateChannel.Email,
    RenderAudience Audience = RenderAudience.Staff,
    // Zona de quien lee (P18): si no viene, la de la oficina; sin oficina, UTC rotulado.
    string? TimeZoneId = null
);

/// <param name="DispatchScope">
/// Carril pedido, derivado de <see cref="SenderPolicy"/> (<c>OfficePreferred</c> → <c>TenantPreferred</c>; el resto,
/// <c>System</c>). Viaja como string, no como enum: el enum real vive en Notification y una
/// diferencia de serializacion aca se pierde en silencio, que es como se perdio InlineAssets entero.
/// </param>
/// <param name="VersionNumber">SCR-10: versión de la plantilla usada, para saber qué contenido salió.</param>
/// <param name="LayoutVersionNumber">Versión del layout usada. Null en push, que no tiene layout.</param>
/// <param name="SenderPolicy">
/// SCR-004: política de remitente de la clave (<c>SystemOnly</c>, <c>SystemBranded</c>, <c>OfficePreferred</c>), como
/// texto. Postmaster decide el carril con ella; <see cref="DispatchScope"/> se sigue enviando por compatibilidad.
/// </param>
public sealed record RenderedContent(
    string Subject,
    string Html,
    string? Text,
    IReadOnlyList<InlineAsset> InlineAssets,
    string DispatchScope,
    string? TemplateKey = null,
    int? VersionNumber = null,
    int? LayoutVersionNumber = null,
    string? SenderPolicy = null,
    // SCR-PD: variables declaradas y no sensibles del envío (evidencia) y versión de la marca usada.
    IReadOnlyDictionary<string, string>? EvidenceVariables = null,
    long? BrandVersion = null
)
{
    /// <summary>Preserva a los callers y tests anteriores al carril por layout.</summary>
    public RenderedContent(string Subject, string Html, string? Text, IReadOnlyList<InlineAsset> InlineAssets)
        : this(Subject, Html, Text, InlineAssets, DispatchScopes.System) { }
}

/// <summary>Los dos carriles que el layout puede pedir. Strings, porque cruzan HTTP.</summary>
public static class DispatchScopes
{
    public const string System = "System";
    public const string TenantPreferred = "TenantPreferred";
}
