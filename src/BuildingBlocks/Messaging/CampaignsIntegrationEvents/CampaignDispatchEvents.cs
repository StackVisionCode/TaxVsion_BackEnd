using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CampaignsIntegrationEvents;

// ---------------------------------------------------------------------------
// Contrato dispatch/result común a todos los canales (documents/architecture/campaigns/
// campaigns/Commands_And_Events.md §2). Campaigns es un orquestador agnóstico que NO envía:
// publica CampaignDispatchRequested por unidad destinatario/canal y aplica CampaignDispatchResult.
// Correlación opaca por DispatchId (por intento) — el ejecutor la devuelve intacta. SIN dinero.
// ---------------------------------------------------------------------------

/// <summary><c>campaign.dispatch.requested.v1</c> — pedido de envío de UNA unidad (destinatario/canal).</summary>
[MessageIdentity("BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignDispatchRequestedIntegrationEvent")]
public sealed record CampaignDispatchRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid CampaignId { get; init; }
    public required Guid RunId { get; init; }
    public required Guid RecipientId { get; init; }
    public required int AttemptNo { get; init; }
    public required string DispatchId { get; init; }
    public required string Channel { get; init; } // Email | Sms | WhatsApp | Push | InApp
    public required string ContactRef { get; init; }
    public string? Email { get; init; }
    public string? PhoneE164 { get; init; }

    /// <summary>Nombre del destinatario (de Customer/Contact) para sustituir {{first_name}}/{{full_name}}/… en los ejecutores.</summary>
    public string? RecipientName { get; init; }
    public string? SenderRef { get; init; }
    public string? ContentRef { get; init; }

    // Contenido resuelto/congelado del run (slice 3: inline; el ContentRef inmutable + render Scribe es fase posterior).
    public string? Subject { get; init; }
    public string? Body { get; init; }

    // Campos opcionales de Push/In-App. Ausentes = comportamiento anterior.

    /// <summary>Qué es <see cref="ContactRef"/>: <c>Customer</c> (CustomerId), <c>User</c> o <c>Contact</c>.</summary>
    public string? RecipientKind { get; init; }

    /// <summary>Propósito de la campaña: <c>OfficeUpdate</c> | <c>Promotion</c>. Ausente = <c>Promotion</c>.</summary>
    public string? Purpose { get; init; }

    /// <summary>Ruta del portal a la que lleva el aviso.</summary>
    public string? ActionPath { get; init; }

    /// <summary>Clave para colapsar avisos repetidos del mismo run en el dispositivo.</summary>
    public string? CollapseKey { get; init; }

    /// <summary>Después de esta hora el aviso ya no sirve.</summary>
    public DateTime? ExpiresAtUtc { get; init; }

    /// <summary>
    /// Push: solo dispositivos con actividad en estos días (política de Campaigns, CMP-030). Opcional: sin valor, el
    /// ejecutor usa su ventana por defecto.
    /// </summary>
    public int? DeviceMaxIdleDays { get; init; }

    /// <summary>
    /// In-App: destino del botón del aviso (<c>Documents</c> | <c>Appointments</c> | <c>Forms</c> | <c>Messages</c>).
    /// Opcional: sin valor el aviso no lleva botón.
    /// </summary>
    public string? InAppAction { get; init; }

    /// <summary>
    /// MAIL-02: Email, token opaco de baja del destinatario (no revela datos). El ejecutor arma con él el enlace de
    /// baja y <c>List-Unsubscribe</c>. Opcional: un emisor viejo no lo manda.
    /// </summary>
    public string? UnsubscribeToken { get; init; }

    /// <summary>MAIL-02: Email, nombre de la oficina y su dirección postal para el pie (CAN-SPAM). Opcionales.</summary>
    public string? OfficeName { get; init; }

    public string? OfficePostalAddress { get; init; }
}

/// <summary><c>campaign.dispatch.result.v1</c> — resultado reportado por el ejecutor de canal.</summary>
[MessageIdentity("BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignDispatchResultIntegrationEvent")]
public sealed record CampaignDispatchResultIntegrationEvent : IntegrationEvent
{
    public required Guid CampaignId { get; init; }
    public required Guid RunId { get; init; }
    public required string DispatchId { get; init; }
    public required string Outcome { get; init; } // Accepted | Delivered | Failed | Skipped | Unknown
    public string? ProviderRef { get; init; }
    public string? Reason { get; init; }

    /// <summary>Push: dispositivos a los que se intentó enviar. Ausente = no aplica.</summary>
    public int? DevicesAttempted { get; init; }

    /// <summary>Push: dispositivos que el proveedor aceptó. Ausente = no aplica.</summary>
    public int? DevicesAccepted { get; init; }
}

/// <summary><c>campaign.run.started.v1</c> — publicado al arrancar una ejecución.</summary>
[MessageIdentity("BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignRunStartedIntegrationEvent")]
public sealed record CampaignRunStartedIntegrationEvent : IntegrationEvent
{
    public required Guid CampaignId { get; init; }
    public required Guid RunId { get; init; }
    public required int RecipientCount { get; init; }
    public required string TriggeredBy { get; init; }
}

/// <summary><c>campaign.run.completed.v1</c> — publicado al cerrar una ejecución (alimenta reporting y consumidores externos).</summary>
[MessageIdentity("BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignRunCompletedIntegrationEvent")]
public sealed record CampaignRunCompletedIntegrationEvent : IntegrationEvent
{
    public required Guid CampaignId { get; init; }
    public required Guid RunId { get; init; }
    public required string TerminalStatus { get; init; }
    public required int RecipientCount { get; init; }
    public required int Delivered { get; init; }
    public required int Accepted { get; init; }
    public required int Failed { get; init; }
    public required int Skipped { get; init; }
    public required int Unknown { get; init; }
}
