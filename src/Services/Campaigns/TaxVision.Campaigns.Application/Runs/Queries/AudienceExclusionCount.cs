namespace TaxVision.Campaigns.Application.Runs.Queries;

/// <summary>Excluidos de un canal por un motivo (mismos códigos que el informe del run).</summary>
public sealed record AudienceExclusionCount(string Reason, int Count);
