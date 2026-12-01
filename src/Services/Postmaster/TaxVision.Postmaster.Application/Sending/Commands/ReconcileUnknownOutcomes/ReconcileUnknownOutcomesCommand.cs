namespace TaxVision.Postmaster.Application.Sending.Commands.ReconcileUnknownOutcomes;

/// <summary>Una vuelta de reconciliación de envíos por el buzón con resultado desconocido (SCR-PC).</summary>
/// <param name="SinceUtc">Solo los encolados desde aquí (por defecto, las últimas 24 horas).</param>
/// <param name="MaxPerRun">Tope de consultas a Connectors por vuelta.</param>
public sealed record ReconcileUnknownOutcomesCommand(DateTime SinceUtc, int MaxPerRun, DateTime NowUtc);
