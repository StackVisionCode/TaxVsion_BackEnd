namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>COM-017: nombre y descripción en inglés y en español de un plan, módulo o add-on.</summary>
public sealed record CatalogLabelsRequest(string? EnName, string? EnDescription, string? EsName, string? EsDescription);
