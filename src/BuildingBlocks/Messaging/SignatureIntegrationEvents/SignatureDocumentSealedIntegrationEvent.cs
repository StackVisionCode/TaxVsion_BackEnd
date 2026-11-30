using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SignatureIntegrationEvents;

/// <summary>Un documento concreto de la solicitud terminó su pipeline de sellado.</summary>
[MessageIdentity("BuildingBlocks.Messaging.SignatureIntegrationEvents.SignatureDocumentSealedIntegrationEvent")]
public sealed record SignatureDocumentSealedIntegrationEvent : IntegrationEvent
{
    public required Guid SignatureRequestId { get; init; }
    public required Guid CreatedByUserId { get; init; }
    public required string IdempotencyKey { get; init; }
    public required Guid DocumentId { get; init; }
    public required Guid SealedFileId { get; init; }
    public required string DocumentHashPost { get; init; }
    public Guid? CertificateFileId { get; init; }
    public required DateTime SealedAtUtc { get; init; }

    /// <summary>Nivel real del sello (<c>Degraded</c>, <c>BaselineB</c>, <c>BaselineT</c>, <c>BaselineLT</c>). Opcional.</summary>
    public string? SealLevel { get; init; }

    /// <summary>Pie aplicado al sellar (<c>Compact</c> o <c>None</c>). Opcional.</summary>
    public string? FooterMode { get; init; }

    /// <summary>Páginas que quedaron sin pie por la salvaguarda de contenido. Opcional.</summary>
    public int? FooterSkippedPages { get; init; }

    /// <summary>P-18: correlación de negocio con el origen. Nulo para solicitudes creadas fuera de un formulario.</summary>
    public SignatureExternalReference? ExternalReference { get; init; }
}
