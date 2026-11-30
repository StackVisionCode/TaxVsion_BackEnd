namespace TaxVision.Notification.Application.Common;

/// <summary>Resultado del canal in-app: qué decidió el gate y si el aviso salió hacia Communication.</summary>
public sealed record InAppDispatchOutcome(DeliveryGateDecision Decision, bool Published);
