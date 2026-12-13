using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Commands.RefundSaaSPayment;

public enum SaaSPaymentRefundPlanKind
{
    /// <summary>Hay que llamar al proveedor con esta clave.</summary>
    Execute = 1,

    /// <summary>La misma petición ya se registró: no se llama al proveedor.</summary>
    AlreadyCompleted = 2,

    /// <summary>La petición pudo reembolsar sin registro: se concilia, nunca se reenvía.</summary>
    NeedsReconciliation = 3,
}

/// <summary>Lo que el proveedor tiene que recibir. Sale de la intención guardada: es igual en cada reintento.</summary>
public sealed record SaaSPaymentRefundPlan(
    SaaSPaymentRefundPlanKind Kind,
    Guid TenantId,
    Guid RequestId,
    PaymentProviderCode Provider,
    string ChargeReference,
    Money Amount,
    string Reason,
    string ProviderKey
);
