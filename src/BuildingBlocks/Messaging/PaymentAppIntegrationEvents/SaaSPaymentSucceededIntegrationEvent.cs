using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.PaymentAppIntegrationEvents;

/// <summary>
/// Un cobro SaaS de un tenant REAL quedó confirmado. Es el disparador del recibo: Documents lo consume y
/// genera el PDF. A diferencia de los eventos por tipo (renovación, asientos, add-on, plan…), que le dicen a
/// Subscription QUÉ aprovisionar, éste solo dice que se cobró y cuánto — lo único que un recibo necesita.
/// <para>
/// El primer pago de un onboarding NO viaja por acá: nace sin tenant y ya tiene su propio recibo, pedido por
/// Auth cuando la saga termina (<see cref="OnboardingPaymentSucceededIntegrationEvent"/>).
/// </para>
/// Alias v1.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSPaymentSucceededIntegrationEvent")]
public sealed record SaaSPaymentSucceededIntegrationEvent : IntegrationEvent
{
    /// <summary>Motivo con el que Auth pide el correo del recibo por el canal de correos de suscripción.</summary>
    public const string EmailReason = "PaymentReceived";

    public required Guid SaaSPaymentId { get; init; }

    /// <summary>Nombre de la oficina a la que se le cobró. Lo pone PaymentApp, que ya tiene la proyección
    /// de tenants: así Documents no necesita una propia solo para el recibo.</summary>
    public required string OfficeName { get; init; }

    /// <summary>Datos de facturación de la oficina (perfil de Tenant proyectado en PaymentApp). Null o
    /// campos vacíos = el recibo muestra solo <see cref="OfficeName"/>, como antes.</summary>
    public SaaSBilledToData? BilledTo { get; init; }

    /// <summary>Tipo de cobro (<c>SaaSPaymentType</c> como string): de ahí sale el concepto del recibo.</summary>
    public required string PaymentType { get; init; }
    public required long AmountPaidCents { get; init; }
    public required string Currency { get; init; }
    public required DateTime PaidAtUtc { get; init; }

    /// <summary>Últimos caracteres de la referencia del proveedor, nunca la referencia completa.</summary>
    public required string ProviderReferenceMask { get; init; }

    /// <summary>
    /// Cuántas unidades se cobraron y a qué precio, para que el recibo pueda decir "3 × $10.53" y no solo el
    /// total. Ausentes cuando el cobro no tiene unidades que contar; PaymentApp solo las manda si multiplican
    /// exactamente el importe cobrado.
    /// </summary>
    public int? Quantity { get; init; }
    public long? UnitAmountCents { get; init; }

    // CAT-F9-G2: identidad del SKU cobrado para que el recibo diga "Storage +10 GB" en vez de
    // "Add-on". Opcional (null para pagos legacy o para los callers que aún no lo setean).
    public string? ConceptCode { get; init; }
    public string? ConceptDisplayName { get; init; }

    /// <summary>Una línea por cosa cobrada cuando el cobro tiene varias; el recibo las detalla. Null en el resto.</summary>
    public IReadOnlyList<SaaSChargeLine>? Lines { get; init; }

    /// <summary>Descuento del cobro (ya restado en AmountPaidCents) y su fuente (Code | Admin), para el recibo.
    /// Null sin descuento y en eventos viejos.</summary>
    public long? DiscountAmountCents { get; init; }
    public string? DiscountSource { get; init; }

    /// <summary>Cómo se muestra el descuento en el recibo ("Promo code SPRI…0420 · 20% off"). Null en eventos viejos.</summary>
    public string? DiscountLabel { get; init; }

    /// <summary>El descuento como datos (tipo, código enmascarado, porcentaje o monto) para que el recibo arme la frase
    /// en su idioma. Null en eventos viejos: queda <see cref="DiscountLabel"/> de respaldo.</summary>
    public BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms { get; init; }

    /// <summary>F59: hay que mandar el recibo por correo. False en eventos viejos, al reponer un PDF perdido y en los
    /// cobros que ya tienen su propio correo.</summary>
    public bool EmailReceipt { get; init; }
}

/// <summary>"Billed to" del recibo: nombre legal, EIN y dirección postal en una línea. Todo opcional.</summary>
public sealed record SaaSBilledToData(string? LegalName, string? Ein, string? Address);
