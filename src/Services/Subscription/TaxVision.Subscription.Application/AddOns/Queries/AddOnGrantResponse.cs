namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>Una clave que concede un add-on por unidad: cuánto y con qué regla (F9/F10).</summary>
public sealed record AddOnGrantResponse(string Key, string ValueType, string Amount, string MergeStrategy);
