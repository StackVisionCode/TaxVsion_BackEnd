namespace TaxVision.Notification.Application.Common;

/// <summary>Un aviso a los administradores de la oficina: el kind, el correo de Scribe y los parámetros de la campana.</summary>
public sealed record OfficeAdminAlert(
    Guid TenantId,
    Guid SourceEventId,
    string SourceEventType,
    DateTime OccurredAtUtc,
    string Kind,
    string EmailEventKey,
    IReadOnlyDictionary<string, object?> EmailVariables,
    IReadOnlyDictionary<string, string> InAppParams,
    string? ResourceId = null,
    bool WithPush = false,
    // Sin campana: la oficina cerrada no tiene shell (CP-08).
    bool WithInApp = true
);
