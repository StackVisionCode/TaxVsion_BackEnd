using TaxVision.Connectors.Application.Providers;

namespace TaxVision.Connectors.Application.Messages;

/// <summary>M2M — <c>POST /connectors/accounts/{accountId}/send</c> (D3 §3.7).</summary>
/// <param name="IdempotencyKey">SCR-PC: con la misma clave devuelve el resultado guardado y no envía otra vez.</param>
/// <param name="Automated">Lo pidió un proceso automático: cuenta para el tope diario del buzón.</param>
public sealed record SendMessageCommand(
    Guid TenantId,
    Guid AccountId,
    OutboundMessage Message,
    string? IdempotencyKey = null,
    bool Automated = false
);
