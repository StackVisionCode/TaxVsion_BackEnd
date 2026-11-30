namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// Una consecuencia del cambio de plan: <c>module_removed</c>, <c>feature_removed</c>, <c>limit_reduced</c> u
/// <c>over_capacity</c>. <see cref="Used"/> es el consumo medido, si su servicio lo publica.
/// </summary>
public sealed record PlanChangeConsequence(
    string Type,
    string Key,
    string? From,
    string? To,
    long? Used,
    bool Blocking
);
