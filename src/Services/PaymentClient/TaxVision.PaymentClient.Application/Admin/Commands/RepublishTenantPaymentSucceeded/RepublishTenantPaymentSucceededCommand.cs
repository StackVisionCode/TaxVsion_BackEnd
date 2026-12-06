using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.PaymentClient.Application.Admin.Commands.RepublishTenantPaymentSucceeded;

/// <summary>
/// Reposición de plataforma: vuelve a publicar la señal "pagado" de los pagos que aprobó el dueño
/// (consulta Q-PCL-2). Por defecto solo simula (<paramref name="DryRun"/>). Ejecutarla pide motivo; con
/// <paramref name="IdempotencyKey"/> la misma petición no se repite. Billing es idempotente por <c>TenantPaymentId</c>.
/// </summary>
public sealed record RepublishTenantPaymentSucceededCommand(
    IReadOnlyList<Guid> TenantPaymentIds,
    Guid ActorUserId,
    bool DryRun = true,
    string? Reason = null,
    string? IdempotencyKey = null,
    PlatformOperatorStamp? Operator = null
);
