namespace TaxVision.Notification.Application.Email.Branding;

/// <summary>
/// SCR-PB: correo de prueba de la marca de correo. <see cref="Email"/> sale del token de quien lo pide; nunca del
/// cuerpo del pedido.
/// </summary>
public sealed record SendBrandingTestEmailCommand(
    Guid TenantId,
    Guid UserId,
    string? Email,
    string? Language,
    string? CorrelationId
);
