namespace TaxVision.Postmaster.Domain.Sending;

/// <summary>Resultado de <see cref="SenderResolutionPolicy"/>: carril, motivo y si el sistema firma en nombre de la oficina.</summary>
public sealed record SenderDecision(DeliveryLane Lane, string Reason, bool OnBehalfOfOffice);
